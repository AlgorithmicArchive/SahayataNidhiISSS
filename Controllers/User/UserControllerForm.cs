using System.Data;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using SahayataNidhi.Models.Entities;
using System.Security.Claims;
using Newtonsoft.Json.Linq;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SahayataNidhi.Services;
using System.Text.RegularExpressions;

namespace SahayataNidhi.Controllers.User
{
    public partial class UserController
    {
        // Helper method to validate email format
        private static bool IsValidEmail(string email)
        {
            if (string.IsNullOrWhiteSpace(email))
                return false;

            try
            {
                var addr = new System.Net.Mail.MailAddress(email);
                return addr.Address == email;
            }
            catch
            {
                return false;
            }
        }


        public int GetShiftedFromTo(string location)
        {
            try
            {
                var locationList = JsonConvert.DeserializeObject<List<JObject>>(location);

                int? districtValue = null;

                foreach (var item in locationList!)
                {
                    var name = item["name"]?.ToString();
                    var valueStr = item["value"]?.ToString();

                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(valueStr))
                        continue;

                    if (name == "Tehsil" && int.TryParse(valueStr, out int tehsil))
                    {
                        return tehsil; // Return immediately if Tehsil found
                    }

                    if (name == "District" && int.TryParse(valueStr, out int district))
                    {
                        districtValue = district; // Store District in case Tehsil not found
                    }
                }

                return districtValue ?? 0; // Return District if Tehsil wasn't found
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Failed to deserialize location JSON.");
                return -1;
            }
        }

        private static async Task<bool> IsDuplicateAccountNumber(SwdjkContext dbcontext, int serviceId, string accountNumber, string ifscCode, string bankName, string? excludeReferenceNumber)
        {
            var applications = await dbcontext.CitizenApplications
                .FromSqlInterpolated($@"
            SELECT * FROM get_duplicate_acc_no(
                {serviceId},
                {accountNumber},
                {ifscCode},
                {bankName}
            )")
                .ToListAsync();

            var otherApplications = applications
                .Where(app =>
                    string.IsNullOrWhiteSpace(excludeReferenceNumber) ||
                    !string.Equals(
                        app.Referencenumber?.Trim(),
                        excludeReferenceNumber.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                .ToList();

            return otherApplications.Any(app =>
                !string.Equals(
                    app.Status?.Trim(),
                    "Rejected",
                    StringComparison.OrdinalIgnoreCase));
        }

        public static async Task<string?> ValidateSubmission(SwdjkContext dbcontext, JToken formDetails, int serviceId, int userId, HttpContext httpContext, string? excludeReferenceNumber = null, List<string>? fieldsToValidate = null)
        {
            if (fieldsToValidate is { Count: 0 })
                throw new ArgumentException("fieldsToValidate must be null or non-empty.",
                                            nameof(fieldsToValidate));

            bool ShouldValidate(string field) =>
                fieldsToValidate == null ||
                fieldsToValidate.Contains(field, StringComparer.OrdinalIgnoreCase);

            // ── 1. Duplicate Account Number ─────────────────────────────
            if (ShouldValidate("AccountNumber"))
            {
                var accountNumber = FormJsonHelper.FindFieldRecursively(formDetails, "AccountNumber")?["value"]?.ToString();
                var ifscCode = FormJsonHelper.FindFieldRecursively(formDetails, "IfscCode")?["value"]?.ToString();
                var bankName = FormJsonHelper.FindFieldRecursively(formDetails, "BankName")?["value"]?.ToString();

                if (!string.IsNullOrWhiteSpace(accountNumber))
                {
                    if (string.IsNullOrWhiteSpace(ifscCode) || string.IsNullOrWhiteSpace(bankName))
                        return "IFSC and Bank Name are required to validate Account Number.";

                    bool duplicate = await IsDuplicateAccountNumber(
                        dbcontext, serviceId, accountNumber, ifscCode, bankName,
                        excludeReferenceNumber);

                    if (duplicate)
                        return "This Account Number is already registered for this service.";
                }
            }

            // ── 2. IFSC Code Format ─────────────────────────────────────
            if (ShouldValidate("IfscCode"))
            {
                var ifsc = FormJsonHelper.FindFieldRecursively(formDetails, "IfscCode")?["value"]?.ToString();
                if (!string.IsNullOrWhiteSpace(ifsc) &&
                    !Regex.IsMatch(ifsc, @"^[A-Z]{4}0[A-Z0-9]{6}$"))
                {
                    return "Invalid IFSC code. Must be 11 characters (e.g. ABCD0123456).";
                }
            }

            // ── 3. Aadhaar Verification ─────────────────────────────────
            if (ShouldValidate("AadharNumber"))
            {
                var aadhaar = FormJsonHelper.FindFieldRecursively(formDetails, "AadharNumber")?["value"]?.ToString();
                if (!string.IsNullOrWhiteSpace(aadhaar))
                {
                    var verified = httpContext.Session.GetString($"AadhaarVerified_{userId}");
                    if (string.IsNullOrEmpty(verified))
                        return "Aadhaar verification is required before submitting the application.";
                    if (!string.Equals(verified, aadhaar, StringComparison.Ordinal))
                        return "Aadhaar number does not match the verified Aadhaar.";
                }
            }

            return null;
        }

        /// <summary>
        /// Rebuilds the legacy nested shape from a flat key/value map, using the
        /// service's Formelement config as the structural source of truth.
        ///   Nested = { "Section": [ { label, name, value|Enclosure|File, additionalFields: [...] } ] }
        /// </summary>
        /// <summary>
        /// Rebuilds the legacy nested shape from a flat key/value map, using the
        /// service's Formelement config as the structural source of truth.
        ///   Nested = { "Section": [ { label, name, value|Enclosure|File, additionalFields: [...] } ] }
        /// </summary>
        private static JObject BuildNestedFromFlat(
            JObject flatDetails,
            JArray formConfig,
            Dictionary<string, string> uploadedFilePaths)   // fieldName -> saved file path
        {
            var result = new JObject();
            var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Pass 0 – collect every field name in config (including unselected branches)
            void Collect(JObject f)
            {
                var n = f["name"]?.ToString();
                if (!string.IsNullOrEmpty(n)) knownNames.Add(n);
                if (f["additionalFields"] is JObject add)
                    foreach (var kv in add)
                        if (kv.Value is JArray arr)
                            foreach (JObject af in arr) Collect(af);
            }
            foreach (JObject sec in formConfig)
                if (sec["fields"] is JArray fs)
                    foreach (JObject f in fs) Collect(f);

            // Pass 1 – walk config, pull values out of the flat object
            JObject BuildField(JObject cfg)
            {
                var name = cfg["name"]?.ToString();
                if (string.IsNullOrEmpty(name)) return null!;

                var type = cfg["type"]?.ToString();

                // ---- FIX: skip hidden dependent enclosures ----
                // The frontend omits these from the flat payload (walk() returns early).
                // If we still emit an empty shell here, UpdateApplicationDetails will
                // see a field with no File and conclude the user "removed" the file,
                // deleting it via helper.DeleteFile(oldFilePath). Skipping them here
                // matches the old processField() behaviour exactly.
                if (type == "enclosure")
                {
                    var isDepToken = cfg["isDependentEnclosure"];
                    bool isDep;
                    if (isDepToken == null || isDepToken.Type == JTokenType.Null)
                        isDep = false;
                    else if (isDepToken.Type == JTokenType.Boolean)
                        isDep = isDepToken.Value<bool>();
                    else
                        isDep = !string.IsNullOrEmpty(isDepToken.ToString());

                    var depField = cfg["dependentField"]?.ToString();

                    if (isDep && !string.IsNullOrEmpty(depField))
                    {
                        var depVal = flatDetails[depField]?.ToString() ?? "";
                        var depValuesArr = cfg["dependentValues"] as JArray ?? new JArray();
                        bool shouldShow = depValuesArr.Any(v =>
                            string.Equals(v?.ToString(), depVal, StringComparison.OrdinalIgnoreCase));

                        if (!shouldShow)
                            return null!;
                    }
                }

                var output = new JObject
                {
                    ["label"] = cfg["label"]?.DeepClone(),
                    ["name"] = name
                };

                JToken selectedValue = null!;

                if (type == "enclosure")
                {
                    selectedValue = flatDetails[name]!;
                    if (selectedValue != null)
                        output["Enclosure"] = selectedValue.DeepClone();

                    if (uploadedFilePaths.TryGetValue(name, out var uploadedPath))
                        output["File"] = uploadedPath;
                    else if (flatDetails.TryGetValue($"{name}_file", out var fileVal))
                        output["File"] = fileVal.DeepClone();           // string path OR null (explicit removal)
                }
                else if (type == "file" ||
                         string.Equals(name, "ApplicantImage", StringComparison.OrdinalIgnoreCase))
                {
                    if (uploadedFilePaths.TryGetValue(name, out var uploadedPath))
                        output["File"] = uploadedPath;
                    else if (flatDetails[name] != null)
                        output["File"] = flatDetails[name]!.DeepClone();
                }
                else
                {
                    output["value"] = flatDetails[name]?.DeepClone() ?? JValue.CreateString("");
                    selectedValue = flatDetails[name]!;
                }

                // additionalFields: only the branch matching the selected value, as an array
                if (cfg["additionalFields"] is JObject addCfg && addCfg.HasValues)
                {
                    var key = selectedValue?.ToString() ?? "";
                    if (addCfg[key] is JArray branch)
                    {
                        var built = new JArray();
                        foreach (JObject af in branch)
                        {
                            var b = BuildField(af);
                            if (b != null) built.Add(b);
                        }
                        output["additionalFields"] = built;
                    }
                }

                return output;
            }

            foreach (JObject section in formConfig)
            {
                var sectionName = section["section"]?.ToString();
                var fields = section["fields"] as JArray;
                if (string.IsNullOrEmpty(sectionName) || fields == null) continue;

                var built = new JArray();
                foreach (JObject fieldCfg in fields)
                {
                    var b = BuildField(fieldCfg);
                    if (b != null) built.Add(b);
                }
                result[sectionName] = built;
            }

            // Pass 2 – dynamic "Other Document" entries (not in config, name pattern CustomDocument_*)
            var dynamicDocs = flatDetails.Properties()
                .Where(p => !p.Name.EndsWith("_file", StringComparison.OrdinalIgnoreCase)
                            && !knownNames.Contains(p.Name)
                            && (p.Value is JValue || p.Value is JArray))
                .ToList();

            if (dynamicDocs.Count > 0)
            {
                if (result["Documents"] is not JArray docs)
                {
                    docs = new JArray();
                    result["Documents"] = docs;
                }

                foreach (var p in dynamicDocs)
                {
                    var entry = new JObject
                    {
                        ["label"] = "Other Document",
                        ["name"] = p.Name,
                        ["Enclosure"] = p.Value.DeepClone()
                    };
                    if (uploadedFilePaths.TryGetValue(p.Name, out var up))
                        entry["File"] = up;
                    else if (flatDetails.TryGetValue($"{p.Name}_file", out var fv))
                        entry["File"] = fv.DeepClone();
                    docs.Add(entry);
                }
            }

            return result;
        }

        [HttpPost]
        public async Task<IActionResult> InsertFormDetails([FromForm] IFormCollection form)
        {
            int userId = Convert.ToInt32(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);

            // --- Safe parsing for serviceId with DB fallback ---
            int serviceId = 0;
            string serviceIdStr = form["serviceId"].ToString();
            if (!int.TryParse(serviceIdStr, out serviceId))
            {
                string refNum = form["referenceNumber"].ToString();
                if (!string.IsNullOrEmpty(refNum))
                {
                    var existingApp = await dbcontext.CitizenApplications
                        .AsNoTracking()
                        .FirstOrDefaultAsync(a => a.Referencenumber == refNum);

                    if (existingApp != null)
                    {
                        serviceId = existingApp.Serviceid;
                    }
                }

                if (serviceId == 0)
                {
                    return Json(new { status = false, message = "Invalid or missing ServiceId." });
                }
            }

            string status = form["status"].ToString();
            string ReferenceNumber = form["referenceNumber"].ToString();

            // Determine DB status based on user role
            string dbStatus = status;
            bool isKioskOperator = User.IsInRole("Kios Operator");
            if (isKioskOperator && status == "Initiated")
            {
                dbStatus = "Incomplete";
            }

            // ---- Flat vs nested detection ----
            var raw = JObject.Parse(form["formDetails"].ToString());
            bool isNested = raw.Properties()
                .Any(p => p.Value is JArray arr && arr.Count > 0 && arr[0] is JObject);

            var service = await dbcontext.Services.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Serviceid == serviceId);

            JObject formDetailsObj;
            if (isNested)
            {
                formDetailsObj = raw;
            }
            else
            {
                if (service == null)
                    return Json(new { status = false, message = "Service not found." });

                var formConfig = JArray.Parse(service.Formelement ?? "[]");

                var fileMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in form.Files)
                {
                    fileMap[file.Name] = await helper.GetFilePath(file, null, null, "document");
                }

                formDetailsObj = BuildNestedFromFlat(raw, formConfig, fileMap);
            }

            var formdetailsToken = (JToken)formDetailsObj;

            int districtId = Convert.ToInt32(
                FormJsonHelper.FindFieldRecursively(formdetailsToken, "District")!["value"]);
            var districtDetails = await dbcontext.District.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Districtid == districtId);

            if (districtDetails == null || service == null)
                return Json(new { status = false, message = "District or service not found." });

            int divisionCode = 0;
            int locationValue;
            string locationLevel;

            var validationError = await ValidateSubmission(
                dbcontext, formdetailsToken, serviceId, userId, HttpContext,
                excludeReferenceNumber: string.IsNullOrEmpty(ReferenceNumber) ? null : ReferenceNumber);
            if (validationError != null)
                return Json(new { status = false, message = validationError });

            string? tehsilValue = FormJsonHelper
                .FindFieldRecursively(formdetailsToken, "Tehsil")?["value"]?.ToString();
            if (!string.IsNullOrWhiteSpace(tehsilValue))
            {
                locationLevel = "Tehsil";
                locationValue = Convert.ToInt32(tehsilValue);
            }
            else
            {
                locationLevel = "District";
                locationValue = districtId;
            }

            if (locationLevel == "Tehsil")
            {
                var tehsil = await dbcontext.Tswotehsil.AsNoTracking()
                    .FirstOrDefaultAsync(t => t.Tehsilid == locationValue);
                if (tehsil != null)
                {
                    if (tehsil.Districtid == districtId) divisionCode = districtDetails.Division;
                    else
                    {
                        var district = await dbcontext.District.AsNoTracking()
                            .FirstOrDefaultAsync(d => d.Districtid == tehsil.Districtid);
                        divisionCode = district?.Division ?? 0;
                    }
                }
            }
            else
            {
                divisionCode = districtDetails.Division;
            }

            string workFlow = string.Empty;
            string officerRole = string.Empty;
            string officerArea = districtDetails.Districtname!;

            if (string.IsNullOrEmpty(ReferenceNumber))
            {
                int count = GetCountPerDistrict(districtId, serviceId);
                string districtShort = districtDetails.Districtshort!;
                if (string.IsNullOrEmpty(service.Officereditablefield))
                    return Json(new { status = false });

                var players = JArray.Parse(service.Officereditablefield);
                if (players.Count == 0) return Json(new { status = false });

                var filteredWorkflow = new JArray(
                    players.Select(p => new JObject
                    {
                        ["designation"] = p["designation"],
                        ["accessLevel"] = p["accessLevel"]?.ToString() ?? string.Empty,
                        ["status"] = p["status"],
                        ["completedAt"] = p["completedAt"]?.ToString() ?? string.Empty,
                        ["remarks"] = p["remarks"],
                        ["additionalFields"] = "",
                        ["playerId"] = p["playerId"],
                        ["prevPlayerId"] = p["prevPlayerId"],
                        ["nextPlayerId"] = p["nextPlayerId"],
                        ["canPull"] = p["canPull"]
                    })
                );

                filteredWorkflow[0]["status"] = "pending";
                officerRole = filteredWorkflow[0]["designation"]?.ToString() ?? string.Empty;
                workFlow = filteredWorkflow.ToString(Formatting.None);

                var finYear = helper.GetCurrentFinancialYear();
                var ReferenceNumberAlphaNumber =
                    "JK-" + service.Nameshort + "-" + districtShort + "/" + finYear + "/" + count;
                var random = new Random();
                ReferenceNumber =
                    "01" + service.Serviceid.ToString("D2") +
                    districtDetails.Districtid.ToString("D2") +
                    finYear.Split("-")[1] + random.Next(100, 1000) + count;

                var createdAt = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture);

                var newFormDetails = new CitizenApplications
                {
                    Referencenumber = ReferenceNumber,
                    Referencenumberalphanumeric = ReferenceNumberAlphaNumber,
                    CitizenId = userId,
                    Serviceid = serviceId,
                    Districtuidforbank = null,
                    Formdetails = formDetailsObj.ToString(),
                    Currentplayer = 0,
                    Workflow = workFlow,
                    Status = dbStatus,
                    Datatype = "new",
                    Division = divisionCode,
                    CreatedAt = createdAt
                };
                dbcontext.CitizenApplications.Add(newFormDetails);
            }
            else
            {
                var application = await dbcontext.CitizenApplications
                    .FirstOrDefaultAsync(a => a.Referencenumber == ReferenceNumber);
                if (application == null)
                    return Json(new { status = false, message = "Application not found." });

                application.Formdetails = formDetailsObj.ToString();
                if (application.Status != dbStatus)
                    application.Status = dbStatus;
                application.CreatedAt =
                    DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture);
            }

            await dbcontext.SaveChangesAsync();

            // ========== status_counts_snapshot upsert ==========
            if (!string.IsNullOrEmpty(workFlow))
            {
                string takenBy = "";
                try
                {
                    var workflowArray = JArray.Parse(workFlow);
                    if (workflowArray.Count > 0)
                        takenBy = workflowArray[0]["designation"]?.ToString() ?? "";
                }
                catch { }

                using var transaction = await dbcontext.Database
                    .BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                try
                {
                    var snapshotKey = new
                    {
                        p_service_id = serviceId,
                        p_access_level = locationLevel,
                        p_access_code = locationValue,
                        p_division_code = divisionCode,
                        p_taken_by = takenBy,
                        p_data_type = "new"
                    };

                    var existing = await dbcontext.StatusCountsSnapshot.FirstOrDefaultAsync(s =>
                        s.PServiceId == snapshotKey.p_service_id &&
                        s.PAccessLevel == snapshotKey.p_access_level &&
                        s.PAccessCode == snapshotKey.p_access_code &&
                        s.PDivisionCode == snapshotKey.p_division_code &&
                        s.PTakenBy == snapshotKey.p_taken_by &&
                        s.PDataType == snapshotKey.p_data_type);

                    if (existing != null)
                    {
                        existing.Pendingcount++;
                        existing.Totalapplications++;
                        existing.CapturedAt = DateTime.UtcNow;
                    }
                    else
                    {
                        dbcontext.StatusCountsSnapshot.Add(new StatusCountsSnapshot
                        {
                            CapturedAt = DateTime.UtcNow,
                            PAccessLevel = snapshotKey.p_access_level,
                            PAccessCode = snapshotKey.p_access_code,
                            PServiceId = snapshotKey.p_service_id,
                            PTakenBy = snapshotKey.p_taken_by,
                            PDivisionCode = snapshotKey.p_division_code,
                            PDataType = snapshotKey.p_data_type,
                            Pendingcount = 1,
                            Totalapplications = 1
                        });
                    }

                    await dbcontext.SaveChangesAsync();
                    await transaction.CommitAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }

            // ========== Conditional acknowledgement generation ==========
            if (dbStatus == "Initiated")
            {
                try
                {
                    var webService = await dbcontext.Webservice
                        .FirstOrDefaultAsync(ws => ws.Serviceid == serviceId && ws.Isactive);
                    if (webService != null)
                    {
                        var onAction = JsonConvert.DeserializeObject<List<string>>(webService.Onaction);
                        if (onAction != null && onAction.Contains("Submission"))
                        {
                            _taskQueue.QueueBackgroundWorkItem(async token =>
                            {
                                using var scope = _serviceScopeFactory.CreateScope();
                                var db = scope.ServiceProvider.GetRequiredService<SwdjkContext>();
                                try
                                {
                                    var fieldMapObj = JObject.Parse(webService.Fieldmappings);
                                    var fieldMap = MapServiceFieldsFromForm(formDetailsObj, fieldMapObj);
                                    await SendApiRequestAsync(webService.Apiendpoint, fieldMap);
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogError(ex, $"Background API failed for {ReferenceNumber}");
                                }
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Failed scheduling API for {ReferenceNumber}");
                }

                string fullPath = await FetchAcknowledgementDetails(ReferenceNumber);
                byte[]? ackData = null;
                string? ackName = null;
                var ackResult = await DisplayFile(fullPath.Split('=')[1]);
                if (ackResult is FileContentResult ackContent)
                {
                    ackData = ackContent.FileContents;
                    ackName = ReferenceNumber.Replace("/", "_") + "_Acknowledgement.pdf";
                }

                JArray? appWorkflow = null;
                try
                {
                    appWorkflow = string.IsNullOrEmpty(workFlow) ? null : JArray.Parse(workFlow);
                }
                catch { }

                await _notifier.DispatchAsync(new NotificationRequest
                {
                    ServiceId = serviceId,
                    Action = "Submission",
                    FormDetails = formDetailsObj,
                    ApplicationWorkflow = appWorkflow,
                    ReferenceNumber = ReferenceNumber,
                    OfficerRole = officerRole,
                    OfficerArea = officerArea,
                    ActionTaken = "Submitted",
                    AttachmentData = ackData,
                    AttachmentName = ackName
                });

                helper.InsertHistory(ReferenceNumber, "Application Submission", "Citizen",
                    "Submitted", locationLevel, locationValue);
                return Json(new { status = true, ReferenceNumber, type = "Submit" });
            }
            else if (dbStatus == "Incomplete" && isKioskOperator)
            {
                return Json(new { status = true, ReferenceNumber, type = "Submit" });
            }
            else
            {
                return Json(new { status = true, ReferenceNumber, type = "Save" });
            }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateApplicationDetails([FromForm] IFormCollection form)
        {
            string referenceNumber = form["referenceNumber"].ToString();
            string returnFieldsJson = form["returnFields"].ToString();
            string formDetailsJson = form["formDetails"].ToString();

            var updatedFieldNames =
                JsonConvert.DeserializeObject<List<string>>(returnFieldsJson) ?? new List<string>();
            var rawSubmitted = JObject.Parse(formDetailsJson);

            // ---- FIX: fetch application FIRST, source serviceid from DB ----
            var application = dbcontext.CitizenApplications
                .FirstOrDefault(a => a.Referencenumber == referenceNumber);

            if (application == null)
                return Json(new { status = false, message = "Application not found" });

            int serviceid = application.Serviceid;

            // ---- Flat vs nested detection & reconstruction ----
            bool isNested = rawSubmitted.Properties()
                .Any(p => p.Value is JArray arr && arr.Count > 0 && arr[0] is JObject);

            JObject submittedFormDetails;
            if (isNested)
            {
                submittedFormDetails = rawSubmitted;
            }
            else
            {
                var serviceCfg = dbcontext.Services.AsNoTracking()
                    .FirstOrDefault(s => s.Serviceid == serviceid);
                if (serviceCfg == null)
                    return Json(new { status = false, message = "Service not found." });

                var formConfig = JArray.Parse(serviceCfg.Formelement ?? "[]");

                var fileMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in form.Files)
                {
                    fileMap[file.Name] = await helper.GetFilePath(file, null, null, "document");
                }

                submittedFormDetails = BuildNestedFromFlat(rawSubmitted, formConfig, fileMap);
            }

            var existingFormDetails = JObject.Parse(application.Formdetails ?? "{}");

            // === 1. Location Change Detection ===
            int shiftedFrom = GetShiftedFromTo(
                JsonConvert.SerializeObject(existingFormDetails["Location"] ?? new JObject()));
            int shiftedTo = shiftedFrom;
            var submittedLocation = submittedFormDetails["Location"];
            if (submittedLocation != null && submittedLocation.HasValues)
                shiftedTo = GetShiftedFromTo(submittedLocation.ToString());

            // === Validation (only for return fields) ===
            var validationError = await ValidateSubmission(
                dbcontext,
                submittedFormDetails,
                application.Serviceid,
                Convert.ToInt32(User.FindFirst(ClaimTypes.NameIdentifier)?.Value),
                HttpContext,
                excludeReferenceNumber: referenceNumber,
                fieldsToValidate: updatedFieldNames
            );

            if (validationError != null)
                return Json(new { status = false, message = validationError });

            // === Helper: Find field by name (supports nested additionalFields) ===
            JObject FindFieldByName(JObject root, string name)
            {
                if (string.IsNullOrEmpty(name)) return null!;

                foreach (var prop in root.Properties())
                {
                    if (prop.Value is JArray section)
                    {
                        foreach (var item in section.OfType<JObject>())
                        {
                            if (string.Equals(item["name"]?.ToString(), name,
                                    StringComparison.OrdinalIgnoreCase))
                                return item;

                            var addFields = item["additionalFields"] as JArray;
                            if (addFields != null)
                            {
                                var nested = addFields.OfType<JObject>()
                                    .FirstOrDefault(n => string.Equals(
                                        n["name"]?.ToString(), name,
                                        StringComparison.OrdinalIgnoreCase));
                                if (nested != null) return nested;
                            }
                        }
                    }
                }
                return null!;
            }

            // === 2. Process ONLY the fields in updatedFieldNames ===
            foreach (string fieldName in updatedFieldNames)
            {
                var uploadedFile = form.Files.FirstOrDefault(f => f.Name == fieldName);
                var submittedField = FindFieldByName(submittedFormDetails, fieldName);
                var existingField = FindFieldByName(existingFormDetails, fieldName);

                if (submittedField == null || existingField == null) continue;

                bool hasNewFileUpload = uploadedFile != null && uploadedFile.Length > 0;
                string? oldFilePath = existingField["File"]?.ToString();
                bool hadFileBefore = !string.IsNullOrEmpty(oldFilePath);

                // --- File upload / replace / remove ---
                if (hasNewFileUpload)
                {
                    if (hadFileBefore)
                    {
                        helper.DeleteFile(oldFilePath!);
                        _logger.LogInformation($"Replaced old file for {fieldName}");
                    }

                    string newPath = await helper.GetFilePath(uploadedFile, null, null, "document");
                    submittedField["File"] = newPath;
                    _logger.LogInformation($"Uploaded new file for {fieldName}: {newPath}");
                }
                else
                {
                    if (submittedField["File"] == null ||
                        submittedField["File"]!.Type == JTokenType.Null ||
                        (submittedField["File"]!.Type == JTokenType.Object &&
                         submittedField["File"]!.HasValues == false))
                    {
                        if (hadFileBefore)
                        {
                            helper.DeleteFile(oldFilePath!);
                            _logger.LogInformation($"User removed file for {fieldName}");
                        }
                        submittedField.Remove("File");
                    }
                    else
                    {
                        if (hadFileBefore)
                        {
                            submittedField["File"] = oldFilePath;
                            _logger.LogInformation($"Preserved existing file for {fieldName}");
                        }
                    }
                }

                // --- Copy all other properties ---
                foreach (var prop in submittedField.Properties())
                {
                    if (prop.Name != "File")
                    {
                        existingField[prop.Name] = prop.Value;
                    }
                }

                if (submittedField["File"] != null)
                    existingField["File"] = submittedField["File"];
                else
                    existingField.Remove("File");
            }

            // === 3. Persist ===
            application.Formdetails = existingFormDetails.ToString();
            application.Additionaldetails = null;

            // === 4. Workflow & History ===
            var workFlow = JsonConvert.DeserializeObject<JArray>(application.Workflow ?? "[]");
            var currentOfficer = workFlow?
                .FirstOrDefault(o => (int?)o["playerId"] == application.Currentplayer);
            if (currentOfficer != null)
            {
                currentOfficer["status"] = "pending";
                if (shiftedFrom != shiftedTo)
                {
                    currentOfficer["shifted"] = true;
                    currentOfficer["shiftedFrom"] = shiftedFrom;
                    currentOfficer["shiftedTo"] = shiftedTo;
                }
            }

            application.Workflow = workFlow?.ToString();
            application.CreatedAt = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt");

            string locationLevel = GetFormFieldValue(existingFormDetails, "Tehsil") != null
                ? "Tehsil" : "District";
            int locationValue = Convert.ToInt32(
                GetFormFieldValue(existingFormDetails, locationLevel ?? "District"));

            dbcontext.SaveChanges();

            // === 5a. Record location shift ===
            if (shiftedFrom != shiftedTo && currentOfficer != null)
            {
                try
                {
                    int? tehsilCode = null;
                    int? districtCode = null;
                    if (existingFormDetails["Location"] is JArray locArray)
                    {
                        foreach (var loc in locArray.OfType<JObject>())
                        {
                            string locName = loc["name"]?.ToString() ?? "";
                            int locValue = loc["value"]?.ToObject<int>() ?? 0;
                            if (locName == "Tehsil") tehsilCode = locValue;
                            else if (locName == "District") districtCode = locValue;
                        }
                    }

                    string designation = currentOfficer["designation"]?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(designation))
                    {
                        await dbcontext.Database.ExecuteSqlRawAsync(
                            @"INSERT INTO application_shifts
                          (reference_number, service_id, designation,
                           shifted_from, shifted_to, tehsil_code, district_code)
                      VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6})
                      ON CONFLICT (reference_number, service_id, designation, shifted_from)
                      DO UPDATE SET shifted_to   = EXCLUDED.shifted_to,
                                    tehsil_code  = EXCLUDED.tehsil_code,
                                    district_code = EXCLUDED.district_code",
                            referenceNumber,
                            application.Serviceid,
                            designation,
                            shiftedFrom,
                            shiftedTo,
                            (object?)tehsilCode ?? DBNull.Value,
                            (object?)districtCode ?? DBNull.Value);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to record application shift for {ReferenceNumber}",
                        referenceNumber);
                }
            }

            helper.InsertHistory(referenceNumber, "Re submission of Application",
                "Citizen", "Re submitted", locationLevel!, locationValue);

            return Json(new
            {
                status = true,
                message = "Application updated successfully",
                type = "Edit",
                referenceNumber
            });
        }

        [HttpPost]
        public async Task<IActionResult> UpdateExpiringDocumentDetails([FromForm] IFormCollection form)
        {
            try
            {
                // Validate required fields
                string referenceNumber = form["referenceNumber"].ToString();
                if (string.IsNullOrWhiteSpace(referenceNumber))
                    return BadRequest(new { status = false, message = "Reference number is required." });

                if (!int.TryParse(form["Serviceid"].ToString(), out int serviceId))
                    return BadRequest(new { status = false, message = "Invalid service ID." });

                string remarks = form["remarks"].ToString() ?? string.Empty;
                string? applicationId = form.ContainsKey("applicationId") && !string.IsNullOrWhiteSpace(form["applicationId"])
                    ? form["applicationId"].ToString()
                    : null;

                // Retrieve service and application
                var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == serviceId);
                if (service == null)
                    return BadRequest(new { status = false, message = $"Service with ID {serviceId} not found." });

                var application = dbcontext.CitizenApplications.FirstOrDefault(a => a.Referencenumber == referenceNumber);
                if (application == null)
                    return BadRequest(new { status = false, message = $"Application with reference number '{referenceNumber}' not found." });

                // Parse formFields from Formdetails
                JToken formFields;
                try
                {
                    formFields = JToken.Parse(application.Formdetails ?? "{}");
                }
                catch (JsonException ex)
                {
                    return BadRequest(new { status = false, message = $"Failed to parse FormFields: {ex.Message}" });
                }

                // Define fields to correct, excluding IfTemporaryDisabilityUdidCardValidUpto initially
                var fieldsToCorrect = new[] { "UdidCardIssueDate", "PercentageOfDisability", "KindOfDisability", "UdidCard" };
                var conditionalFields = new[] { "IfTemporaryDisabilityUdidCardValidUpto" };

                // Check KindOfDisability to determine if IfTemporaryDisabilityUdidCardValidUpto should be included
                string kindOfDisability = form["KindOfDisability"].ToString();
                var finalFieldsToCorrect = kindOfDisability == "TEMPORARY"
                    ? fieldsToCorrect.Concat(conditionalFields).ToArray()
                    : fieldsToCorrect;

                // Get old values
                var oldValues = new JObject();
                foreach (var fieldName in finalFieldsToCorrect)
                {
                    var field = FormJsonHelper.FindFieldRecursively(formFields, fieldName);

                    oldValues[fieldName] =
                        field != null
                        ? (field.TryGetValue("File", out var fileVal) ? fileVal?.ToString()
                          : field.TryGetValue("value", out var val) ? val?.ToString()
                          : null)
                        : null;
                }

                // Get new values, excluding UdidCard (handled separately)
                var newValues = new JObject();
                foreach (var fieldName in finalFieldsToCorrect.Except(new[] { "UdidCard" }))
                {
                    if (form.ContainsKey(fieldName) && !string.IsNullOrWhiteSpace(form[fieldName]))
                    {
                        newValues[fieldName] = form[fieldName].ToString();
                    }
                    else
                    {
                        newValues[fieldName] = null;
                    }
                }

                // Handle UdidCard file
                string? udidCardFileName = null;
                var udidCardFile = form.Files?.FirstOrDefault(f => f.Name == "UdidCard" && f.Length > 0);
                if (udidCardFile != null)
                {
                    // Validate file size (100kb–200kb) and type (.pdf)
                    if (udidCardFile.Length < 100 * 1024 || udidCardFile.Length > 200 * 1024)
                        return BadRequest(new { status = false, message = "UdidCard file size must be between 100kb and 200kb." });

                    if (!udidCardFile.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                        return BadRequest(new { status = false, message = "UdidCard file must be a PDF." });

                    string filePath = await helper.GetFilePath(udidCardFile, null, null, "document");
                    udidCardFileName = Path.GetFileName(filePath);
                }
                else if (form.Keys.Any(k => k == "serverFiles[UdidCard]"))
                {
                    string serverFile = form["serverFiles[UdidCard]"].ToString();
                    if (!string.IsNullOrWhiteSpace(serverFile))
                        udidCardFileName = serverFile;
                }

                // Set new value for UdidCard
                newValues["UdidCard"] = udidCardFileName;

                // Build corrigendumFields
                var corrigendumFields = new JObject();
                foreach (var fieldName in finalFieldsToCorrect)
                {
                    corrigendumFields[fieldName] = new JObject
                    {
                        ["old_value"] = oldValues[fieldName],
                        ["new_value"] = newValues[fieldName],
                        ["additional_values"] = new JObject()
                    };
                }

                corrigendumFields["Files"] = new JObject
                {
                    ["TSWO"] = new JArray(udidCardFileName ?? string.Empty),
                    ["DSWO"] = new JArray()
                };

                // Parse location from Formdetails
                JObject formDetails;
                try
                {
                    formDetails = JObject.Parse(application.Formdetails ?? "{}");
                }
                catch (JsonException ex)
                {
                    return BadRequest(new { status = false, message = $"Failed to parse Formdetails: {ex.Message}" });
                }

                if (!formDetails.TryGetValue("Location", out JToken? locationToken) || locationToken.Type == JTokenType.Null)
                    return BadRequest(new { status = false, message = "'Location' property is missing or null in Formdetails." });

                string location = locationToken.ToString();

                // Parse Officereditablefield for workflow
                JArray players;
                try
                {
                    players = JArray.Parse(service.Officereditablefield ?? "[]");
                }
                catch (JsonException ex)
                {
                    return BadRequest(new { status = false, message = $"Failed to parse Officereditablefield: {ex.Message}" });
                }

                if (players.Count == 0)
                    return Json(new { status = false, message = "No workflow players defined for this service." });

                // Generate CorrigendumId (improved to avoid collisions)
                var locationObj = JArray.Parse(location);
                int districtId = Convert.ToInt32(locationObj.First(l => l["name"]!.ToString() == "District")!["value"]);
                var finYear = helper.GetCurrentFinancialYear();
                var districtDetails = dbcontext.District.FirstOrDefault(s => s.Districtid == districtId);
                if (districtDetails == null)
                    return BadRequest(new { status = false, message = $"District with ID {districtId} not found." });

                string districtShort = districtDetails.Districtshort!;

                // Get count for corrigendum - we need to implement this method for PostgreSQL
                int count = GetCountPerDistrict(districtId, serviceId, "Amendment");

                string corrigendumNumber = string.Format(
                    "01{0:D2}{1:D2}{2}{3}{4:D4}",
                    service.Serviceid,
                    districtDetails.Districtid,
                    "03",
                    finYear.Split('-')[1],
                    count + 1
                );

                // Build workflow
                var filteredWorkflow = new JArray();
                foreach (var player in players)
                {
                    var filteredPlayer = new JObject
                    {
                        ["designation"] = player["designation"],
                        ["accessLevel"] = player["accessLevel"],
                        ["status"] = player["status"],
                        ["completedAt"] = player["completedAt"],
                        ["remarks"] = player["remarks"],
                        ["playerId"] = player["playerId"],
                        ["prevPlayerId"] = player["prevPlayerId"],
                        ["nextPlayerId"] = player["nextPlayerId"],
                        ["canPull"] = true
                    };
                    filteredWorkflow.Add(filteredPlayer);
                }

                if (filteredWorkflow.Count > 0)
                {
                    filteredWorkflow[0]["status"] = "pending";
                    filteredWorkflow[0]["remarks"] = "";
                    filteredWorkflow[0]["completedAt"] = "";
                }

                var workFlowJson = JsonConvert.SerializeObject(filteredWorkflow);

                var historyEntry = new
                {
                    actionTaker = "Citizen",
                    status = "Correction Submitted",
                    remarks = remarks,
                    actionTakenOn = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt")
                };

                // Create new corrigendum
                var corrigendum = new Corrigendum
                {
                    Corrigendumid = corrigendumNumber,
                    Referencenumber = referenceNumber,
                    Location = location,
                    Corrigendumfields = JsonConvert.SerializeObject(corrigendumFields),
                    Workflow = workFlowJson,
                    Currentplayer = 0,
                    History = JsonConvert.SerializeObject(new List<dynamic> { historyEntry }),
                    Status = "Initiated",
                    Type = "Amendment",
                };

                dbcontext.Corrigendum.Add(corrigendum);
                await dbcontext.SaveChangesAsync();

                return Json(new
                {
                    status = true,
                    message = applicationId != null
                        ? $"Amendment updated with No. {corrigendumNumber} successfully."
                        : $"Amendment with No. {corrigendumNumber} forwarded successfully."
                });
            }
            catch (DbUpdateException ex)
            {
                return StatusCode(500, new { status = false, message = $"Database error occurred: {ex.InnerException?.Message ?? ex.Message}" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { status = false, message = $"An error occurred: {ex.Message}" });
            }
        }
    }
}