using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Element;
using iText.Layout.Properties;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;
using iText.IO.Image;
using iText.Kernel.Colors;
using iText.Layout.Borders;
using iText.Kernel.Pdf.Canvas;
using System.Data;
using System.Dynamic;
using Microsoft.Extensions.Caching.Memory;
using NpgsqlTypes;
using System.Security.Claims;
using SahayataNidhi.Models;
using System.ComponentModel.DataAnnotations.Schema;
using iText.Kernel.Events;
using iText.Kernel.Font;
using iText.IO.Font.Constants;

namespace SahayataNidhi.Controllers.Officer
{
    public partial class OfficerController
    {

        public class CorrigendumSearchResultDto
        {
            public string Corrigendumid { get; set; } = string.Empty;
            public string Referencenumber { get; set; } = string.Empty;
            public string? Location { get; set; }
            public string? Corrigendumfields { get; set; }
            public string? Workflow { get; set; }
            public int Currentplayer { get; set; }
            public string? Type { get; set; }
            public string? History { get; set; }
            public string? Status { get; set; }
            public DateTime Createdat { get; set; }
            public string? Latest_wf_status { get; set; }
            public string? Latest_wf_designation { get; set; }
            public string? Latest_wf_completed_at { get; set; }
            public string? Location_flat { get; set; }
            public int Serviceid { get; set; }
            public string? Datatype { get; set; }
            public string? Applicantname { get; set; }
            public string? Divisionname { get; set; }
            public string? Districtname { get; set; }
            public string? Tehsilname { get; set; }
            public long Totalrecords { get; set; }
        }

        [HttpGet]
        public async Task<IActionResult> GetCorrigendumSanctionLetter(string referenceNumber, string corrigendumId, string type)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    return Unauthorized("Officer details not found.");
                }

                var corrigendum = dbcontext.Corrigendum
                    .FirstOrDefault(c => c.Referencenumber == referenceNumber && c.Corrigendumid == corrigendumId);
                if (corrigendum == null)
                {
                    return NotFound("Corrigendum not found.");
                }

                var application = dbcontext.CitizenApplications.FirstOrDefault(ca => ca.Referencenumber == referenceNumber);
                if (application == null)
                {
                    return NotFound("Citizen application not found.");
                }

                var workflow = JArray.Parse(application.Workflow!);
                _logger.LogInformation($"Workflow: {workflow}");

                JToken sanctionedOfficer = workflow.FirstOrDefault(p => (string)p["status"]! == "sanctioned")!;
                _logger.LogInformation($"Sanction Officer: {sanctionedOfficer}");

                string? completedAtStr = (string?)sanctionedOfficer["completedAt"];
                string? sanctionDate = null;

                if (!string.IsNullOrEmpty(completedAtStr))
                {
                    // Parse the string to DateTime
                    if (DateTime.TryParse(completedAtStr, out DateTime completedAt))
                    {
                        // Format to "dd MMM yyyy"
                        sanctionDate = completedAt.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
                    }
                }

                _logger.LogInformation($"Sanction Date: {sanctionDate}");

                var service = dbcontext.Services
                    .FirstOrDefault(s => s.Serviceid == application.Serviceid);
                if (service == null)
                {
                    return NotFound("Service not found.");
                }

                var corrigendumFieldsObj = JObject.Parse(corrigendum.Corrigendumfields ?? "{}");
                corrigendumFieldsObj.Remove("Files");

                // ✅ Normalize any date-shaped values to dd/MM/yyyy before the PDF
                // renderer sees them, so they don't appear as ISO strings, mismatched
                // separators, or with time components on the printed letter.
                NormalizeCorrigendumDateValues(corrigendumFieldsObj);

                await _pdfService.CreateCorrigendumSanctionPdf(
                    corrigendumFieldsObj.ToString(),
                    referenceNumber,
                    officer,
                    service.Servicename!,
                    corrigendumId,
                    sanctionDate!,
                    type
                );

                var filePath = corrigendumId.Replace("/", "_") + $"_{type}_SanctionLetter.pdf";
                return Json(new { status = true, path = filePath });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { status = false, response = ex.Message });
            }
        }


        [HttpGet]
        public IActionResult GetApplicationForCorrigendum(string referenceNumber, string serviceId, string type, string? applicationId = null)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    return Json(new { status = false, message = "Officer details not found." });
                }

                if (string.IsNullOrWhiteSpace(type) || !new[] { "Corrigendum", "Correction" }.Contains(type))
                {
                    return Json(new { status = false, message = "Invalid or missing type. Must be 'Corrigendum', 'Correction'." });
                }

                if (!int.TryParse(serviceId, out int serviceIdInt))
                {
                    return Json(new { status = false, message = "Invalid serviceId. It must be a numeric value." });
                }

                // Check for any pending corrigendum (for new submissions)
                if (applicationId == null)
                {
                    var pendingCheck = dbcontext.Corrigendum
                        .FromSqlRaw("SELECT * FROM get_corrigendum_by_location_access(@p_officer_access_level, @p_officer_access_code, @p_reference_number, @p_status, @p_corrigendum_id, @p_type, @p_officer_role)",
                            new NpgsqlParameter("@p_officer_access_level", officer.AccessLevel),
                            new NpgsqlParameter("@p_officer_access_code", officer.AccessCode),
                            new NpgsqlParameter("@p_reference_number", referenceNumber),
                            new NpgsqlParameter("@p_status", DBNull.Value),
                            new NpgsqlParameter("@p_corrigendum_id", DBNull.Value),
                            new NpgsqlParameter("@p_type", type),
                            new NpgsqlParameter("@p_officer_role", officer.Role))
                        .ToList();

                    if (pendingCheck.Count != 0)
                    {
                        foreach (var application in pendingCheck)
                        {
                            if (string.IsNullOrEmpty(application.Workflow)) continue;

                            var workflowArray = JArray.Parse(application.Workflow);

                            var isAtCurrentOfficer = workflowArray.Any(item =>
                                string.Equals((string)item["role"]!, officer.Role, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals((string)item["status"]!, "pending", StringComparison.OrdinalIgnoreCase));

                            if (!isAtCurrentOfficer)
                            {
                                if (application.Status?.ToLower() == "initiated")
                                {
                                    return Json(new
                                    {
                                        status = false,
                                        message = $"A {type} is already in progress for this Application Id at another officer level."
                                    });
                                }
                            }

                            if (isAtCurrentOfficer)
                            {
                                applicationId = application.Corrigendumid;
                                break;
                            }
                        }
                    }
                }

                var parameters = new[]
                {
                    new NpgsqlParameter("@referencenumber", referenceNumber),
                    new NpgsqlParameter("@role", officer.Role),
                    new NpgsqlParameter("@officeraccesslevel", officer.AccessLevel),
                    new NpgsqlParameter("@officeraccesscode", officer.AccessCode),
                    new NpgsqlParameter("@serviceid", serviceIdInt),
                    new NpgsqlParameter("@type", type)
                };

                var result = dbcontext.CitizenApplications
                    .FromSqlRaw("SELECT * FROM get_application_for_corrigendum(@referencenumber, @role, @officeraccesslevel, @officeraccesscode, @serviceid, @type)", parameters)
                    .ToList();

                if (!result.Any())
                {
                    return Json(new { status = false, message = "Application not found or you don't have access." });
                }

                var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == serviceIdInt);
                if (service == null)
                {
                    return Json(new { status = false, message = "Service not found." });
                }

                var formElements = JArray.Parse(service.Formelement ?? "[]");
                List<object> allowedForDetails = new List<object>();
                try
                {
                    JObject documentFields = string.IsNullOrEmpty(service.Documentfields)
                        ? new JObject()
                        : JObject.Parse(service.Documentfields);

                    JArray typeFields = documentFields[type] as JArray ?? new JArray();

                    foreach (var field in typeFields)
                    {
                        // ─────────────────────────────────────────────────────
                        // 1. Plain string field name — always visible
                        // ─────────────────────────────────────────────────────
                        if (field.Type == JTokenType.String)
                        {
                            var fieldName = field.ToString();
                            var fieldConfig = formElements
                                .SelectMany(s => s["fields"]?.Values<JObject>() ?? Enumerable.Empty<JObject>())
                                .FirstOrDefault(f => f?["name"]?.ToString() == fieldName);

                            allowedForDetails.Add(new
                            {
                                label = fieldConfig?["label"]?.ToString() ?? fieldName,
                                name = fieldName,
                                type = fieldConfig?["type"]?.ToString() ?? "text",
                                isGroup = false,
                                options = fieldConfig?["options"]?.ToObject<List<object>>() ?? new List<object>(),
                                oldValue = fieldConfig?["value"]?.ToString() ?? "",
                                visibilityCondition = (JToken)null!
                            });
                            continue;
                        }

                        if (field is not JObject fieldObj) continue;

                        // Normalise: property absent OR explicit null → null
                        JToken visibility = fieldObj["visibilityCondition"] ?? fieldObj["visibility_condition"]!;
                        if (visibility != null && visibility.Type == JTokenType.Null) visibility = null!;

                        // ─────────────────────────────────────────────────────
                        // 2. Group entry — has a `fields` array
                        //    Forward the whole visibilityCondition verbatim so
                        //    the frontend can evaluate it against formDetails.
                        // ─────────────────────────────────────────────────────
                        if (fieldObj["fields"] is JArray groupFieldsArray)
                        {
                            var groupLabel = fieldObj["label"]?.ToString()
                                          ?? fieldObj["name"]?.ToString()
                                          ?? "Group";
                            var groupFields = new List<object>();

                            foreach (var f in groupFieldsArray)
                            {
                                if (f.Type == JTokenType.String)
                                {
                                    var fieldName = f.ToString();
                                    var fieldConfig = formElements
                                        .SelectMany(s => s["fields"]?.Values<JObject>() ?? Enumerable.Empty<JObject>())
                                        .FirstOrDefault(fc => fc?["name"]?.ToString() == fieldName);

                                    groupFields.Add(new
                                    {
                                        label = fieldConfig?["label"]?.ToString() ?? fieldName,
                                        name = fieldName,
                                        type = fieldConfig?["type"]?.ToString() ?? "text",
                                        oldValue = fieldConfig?["value"]?.ToString() ?? "",
                                        options = fieldConfig?["options"]?.ToObject<List<object>>() ?? new List<object>()
                                    });
                                }
                                else if (f is JObject nestedFieldObj)
                                {
                                    var fieldName = nestedFieldObj["name"]?.ToString();
                                    var fieldConfig = formElements
                                        .SelectMany(s => s["fields"]?.Values<JObject>() ?? Enumerable.Empty<JObject>())
                                        .FirstOrDefault(fc => fc?["name"]?.ToString() == fieldName);

                                    groupFields.Add(new
                                    {
                                        label = nestedFieldObj["label"]?.ToString() ?? fieldName,
                                        name = fieldName,
                                        type = fieldConfig?["type"]?.ToString() ?? "text",
                                        oldValue = fieldConfig?["value"]?.ToString() ?? "",
                                        options = fieldConfig?["options"]?.ToObject<List<object>>() ?? new List<object>()
                                    });
                                }
                            }

                            allowedForDetails.Add(new
                            {
                                label = groupLabel,
                                name = groupLabel,
                                fields = groupFields,
                                isGroup = true,
                                visibilityCondition = visibility
                            });
                            continue;
                        }

                        // ─────────────────────────────────────────────────────
                        // 3. Single field object — has `name` but no `fields`
                        //    Previously this fell into the group branch and
                        //    produced an empty group, so its visibilityCondition
                        //    was always ignored.
                        // ─────────────────────────────────────────────────────
                        var singleName = fieldObj["name"]?.ToString();
                        if (string.IsNullOrEmpty(singleName)) continue;

                        var singleConfig = formElements
                            .SelectMany(s => s["fields"]?.Values<JObject>() ?? Enumerable.Empty<JObject>())
                            .FirstOrDefault(fc => fc?["name"]?.ToString() == singleName);

                        allowedForDetails.Add(new
                        {
                            label = fieldObj["label"]?.ToString()
                                  ?? singleConfig?["label"]?.ToString()
                                  ?? singleName,
                            name = singleName,
                            type = singleConfig?["type"]?.ToString() ?? "text",
                            isGroup = false,
                            options = singleConfig?["options"]?.ToObject<List<object>>() ?? new List<object>(),
                            oldValue = singleConfig?["value"]?.ToString() ?? "",
                            visibilityCondition = visibility
                        });
                    }
                }
                catch (JsonException ex)
                {
                    return Json(new { status = false, message = $"Failed to parse document fields: {ex.Message}" });
                }

                var formDetailsJson = result[0].Formdetails;
                if (string.IsNullOrEmpty(formDetailsJson))
                {
                    return Json(new { status = false, message = "Form details are missing." });
                }

                JToken formDetailsToken;
                try
                {
                    formDetailsToken = JToken.Parse(formDetailsJson);
                }
                catch (JsonException ex)
                {
                    return Json(new { status = false, message = $"Failed to parse form details: {ex.Message}" });
                }

                var legacyBankMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "STATE BANK OF INDIA", "2" },
                    { "INDIA POST PAYMENTS BANK", "3" },
                    { "INDIA POST PAYMENTS BANK LIMITED", "3" },
                    { "J & K GRAMEEN BANK", "4" },
                    { "THE JAMMU AND KASHMIR BANK LTD./WATERGAM", "1" },
                    { "ELLAQUAI DEHATI BANK", "5" },
                    { "جموں اور کشمیر بینک لمیٹڈ", "1" },
                    { "KASHMIR MERCANTILE CO-OPERATIVE BANK LTD.", "6" },
                    { "KASHMIR MERCANTILE CO OP BANK LTD", "6" },
                    { "THE JAMMU AND KASHMIR BANK LTD.", "1" },
                    { "JAMMU AND KASHMIR BANK LIMITED", "1" }
                };

                if (formDetailsToken is JObject formDetailsObject)
                {
                    foreach (var section in formDetailsObject.Properties())
                    {
                        if (section.Value is not JArray fields) continue;

                        int bankNameIndex = -1;
                        string? resolvedBankIdForSection = null;

                        // ── Pass 1: resolve BankName → id, write the canonical name back ──
                        for (int i = 0; i < fields.Count; i++)
                        {
                            var field = fields[i];
                            if (field["name"]?.ToString() != "BankName") continue;

                            bankNameIndex = i;
                            var val = field["value"]?.ToString();

                            if (string.IsNullOrEmpty(val) || val == "Please Select") continue;

                            string? resolvedBankId = null;

                            // Step 1: normalize input → bank id
                            if (int.TryParse(val, out _))
                            {
                                resolvedBankId = val;
                            }
                            else if (legacyBankMappings.TryGetValue(val, out string? mappedId))
                            {
                                resolvedBankId = mappedId;
                            }
                            else
                            {
                                // Partial-match fallback for legacy names
                                if (val.Contains("JAMMU AND KASHMIR BANK", StringComparison.OrdinalIgnoreCase) ||
                                    val.Contains("جموں اور کشمیر بینک", StringComparison.OrdinalIgnoreCase))
                                {
                                    resolvedBankId = "1";
                                }
                                else if (val.Contains("STATE BANK", StringComparison.OrdinalIgnoreCase))
                                {
                                    resolvedBankId = "2";
                                }
                                else if (val.Contains("INDIA POST", StringComparison.OrdinalIgnoreCase))
                                {
                                    resolvedBankId = "3";
                                }
                                else if (val.Contains("GRAMEEN", StringComparison.OrdinalIgnoreCase))
                                {
                                    resolvedBankId = "4";
                                }
                                else if (val.Contains("ELLAQUAI", StringComparison.OrdinalIgnoreCase))
                                {
                                    resolvedBankId = "5";
                                }
                                else if (val.Contains("KASHMIR MERCANTILE", StringComparison.OrdinalIgnoreCase))
                                {
                                    resolvedBankId = "6";
                                }
                            }

                            // Step 2: bank id → id only. Do NOT rewrite the stored name.
                            if (!string.IsNullOrEmpty(resolvedBankId) &&
                                int.TryParse(resolvedBankId, out int bankId))
                            {
                                var bankExists = dbcontext.Bank.Any(b => b.Id == bankId);
                                if (bankExists)
                                {
                                    resolvedBankIdForSection = resolvedBankId;
                                }
                                else
                                {
                                    resolvedBankIdForSection = null;
                                }
                            }
                        }

                        // ── Pass 2: inject (or update) a BankId field right after BankName ──
                        if (resolvedBankIdForSection != null && bankNameIndex >= 0)
                        {
                            int existingBankIdIndex = -1;
                            for (int i = 0; i < fields.Count; i++)
                            {
                                if (fields[i]["name"]?.ToString() == "BankId")
                                {
                                    existingBankIdIndex = i;
                                    break;
                                }
                            }

                            if (existingBankIdIndex >= 0)
                            {
                                fields[existingBankIdIndex]["value"] = resolvedBankIdForSection;
                            }
                            else
                            {
                                var bankIdField = new JObject
                                {
                                    ["name"] = "BankId",
                                    ["label"] = "BankId",
                                    ["value"] = resolvedBankIdForSection
                                };
                                fields.Insert(bankNameIndex + 1, bankIdField);
                            }
                        }
                    }
                }

                // ------------------ UPDATE FORMDETAILS USING ALL APPROVED CORRIGENDUM/CORRECTION ------------------
                var approvedCorrigenda = dbcontext.Corrigendum
                    .Where(c => c.Referencenumber == referenceNumber &&
                                ((c.Type == "Corrigendum" && c.Status == "Sanctioned") ||
                                 (c.Type == "Correction" && c.Status == "Verified")))
                    .OrderBy(c => c.Createdat)
                    .ToList();

                foreach (var corr in approvedCorrigenda)
                {
                    if (string.IsNullOrEmpty(corr.Corrigendumfields))
                        continue;

                    JObject corrigendumFields;
                    try
                    {
                        corrigendumFields = JObject.Parse(corr.Corrigendumfields);
                    }
                    catch
                    {
                        continue;
                    }

                    foreach (var field in corrigendumFields.Properties())
                    {
                        if (field.Name == "Files" || field.Name == "remarks" || field.Name == "RemovedFields")
                            continue;

                        var newValue = field.Value?["new_value"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(newValue))
                        {
                            UpdateFieldValueRecursively(formDetailsToken, field.Name, newValue);
                        }
                    }

                    // Apply RemovedFields — the whole point of the previous change
                    if (corrigendumFields["RemovedFields"] is JObject removedFields)
                    {
                        foreach (var r in removedFields.Properties())
                        {
                            RemoveFieldValueRecursively(formDetailsToken, r.Name);
                        }
                    }
                }
                // -------------------------------------------------------------------------------

                bool isSanctioned = result[0].Status == "Sanctioned";
                formDetailsToken = ReorderFormDetails(formDetailsToken, referenceNumber, isSanctioned);
                var formDetailsWithCodes = formDetailsToken.DeepClone();
                ReplaceCodeFieldsWithNames(formDetailsToken, false);

                var workFlow = JArray.Parse(result[0].Workflow ?? "[]");
                bool isCurrentOfficer = type == "Correction" && workFlow.Count > result[0].Currentplayer &&
                                       workFlow[result[0].Currentplayer!]!["role"]?.ToString() == officer.Role;

                var nextOfficerDetails = workFlow.Count > 1 ? workFlow[1] : new JObject();
                string? nextOfficerDesignation = (string)nextOfficerDetails["designation"]!;
                string? nextOfficerAccessLevel = (string)nextOfficerDetails["accessLevel"]!;
                string officerArea = GetOfficerArea(nextOfficerAccessLevel, formDetailsWithCodes);

                // ------------------ EXISTING CORRIGENDUM CHECK ------------------
                if (!string.IsNullOrEmpty(applicationId))
                {
                    var existingCorrigendum = dbcontext.Corrigendum
                        .FirstOrDefault(c => c.Corrigendumid == applicationId && c.Type == type);

                    if (existingCorrigendum == null)
                    {
                        return Json(new { status = false, message = $"{type} not found." });
                    }

                    var corrigendumWorkflow = JArray.Parse(existingCorrigendum.Workflow ?? "[]");
                    var currentPlayer = existingCorrigendum.Currentplayer;
                    bool canOfficerEdit = false;
                    string officerDesignation = officer.Role!;

                    foreach (var item in corrigendumWorkflow)
                    {
                        var role = (string)item["role"]!;
                        var designation = (string)item["designation"]!;
                        var status = (string)item["status"]!;

                        if ((string.Equals(role, officer.Role, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(designation, officerDesignation, StringComparison.OrdinalIgnoreCase)) &&
                            string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase))
                        {
                            canOfficerEdit = true;
                            break;
                        }
                    }

                    if (!canOfficerEdit)
                    {
                        return Json(new
                        {
                            status = true,
                            application = result[0],
                            formDetails = formDetailsToken,
                            allowedForDetails,
                            formElements,
                            nextOfficer = nextOfficerDesignation + " " + officerArea,
                            isCurrentOfficer = false,
                            isSanctioned,
                            corrigendumType = type,
                            userRole = officer.Role,
                            existingCorrigendumId = applicationId,
                            canEdit = false,
                            message = $"Found an existing {type} at another officer level. You can view but not edit it."
                        });
                    }

                    var corrigendumFieldsJson = string.IsNullOrEmpty(existingCorrigendum.Corrigendumfields)
                        ? new JObject()
                        : JObject.Parse(existingCorrigendum.Corrigendumfields);

                    var history = JsonConvert.DeserializeObject<List<dynamic>>(existingCorrigendum.History ?? "[]") ?? new List<dynamic>();
                    var columns = new List<dynamic>
            {
                new { accessorKey = "sno", header = "S.No." },
                new { accessorKey = "officer", header = "Officer" },
                new { accessorKey = "actionTaken", header = "Action Taken" },
                new { accessorKey = "remarks", header = "Remarks" },
                new { accessorKey = "actionTakenOn", header = "Action Taken On" },
            };

                    var data = new List<dynamic>();
                    int index = 1;
                    foreach (var item in history)
                    {
                        string officerName = item["officer"]?.ToString() ?? item["actionTaker"]?.ToString() ?? "Unknown";
                        string statusVal = item["status"]?.ToString() ?? "Unknown";
                        string historyRemarks = item["remarks"]?.ToString() ?? "";
                        string actionTakenOn = item["actionTakenOn"]?.ToString() ?? "";

                        data.Add(new
                        {
                            sno = index,
                            officer = officerName,
                            actionTaken = statusVal,
                            remarks = historyRemarks,
                            actionTakenOn
                        });
                        index++;
                    }

                    nextOfficerDetails = new JObject();
                    for (int i = 0; i < corrigendumWorkflow.Count; i++)
                    {
                        var item = corrigendumWorkflow[i];
                        var statusVal = (string)item["status"]!;
                        if (string.Equals(statusVal, "pending", StringComparison.OrdinalIgnoreCase) && i + 1 < corrigendumWorkflow.Count)
                        {
                            nextOfficerDetails = corrigendumWorkflow[i + 1];
                            break;
                        }
                    }

                    nextOfficerDesignation = (string?)nextOfficerDetails["designation"] ?? "Next Officer";
                    nextOfficerAccessLevel = (string?)nextOfficerDetails["accessLevel"] ?? "";
                    officerArea = GetOfficerArea(nextOfficerAccessLevel, formDetailsWithCodes);

                    JArray officerFiles = new JArray();
                    try
                    {
                        var filesToken = corrigendumFieldsJson["Files"];
                        if (filesToken != null)
                        {
                            if (filesToken is JObject filesObject)
                            {
                                var roleShort = officer.RoleShort ?? "";
                                var roleVal = officer.Role ?? "";
                                if (!string.IsNullOrEmpty(roleShort) && filesObject[roleShort] is JArray roleFiles)
                                {
                                    officerFiles = roleFiles;
                                }
                                else if (!string.IsNullOrEmpty(roleVal) && filesObject[roleVal] is JArray roleNameFiles)
                                {
                                    officerFiles = roleNameFiles;
                                }
                                else if (filesObject["TSWO"] is JArray tswoFiles)
                                {
                                    officerFiles = tswoFiles;
                                }
                            }
                            else if (filesToken is JArray filesArray)
                            {
                                officerFiles = filesArray;
                            }
                            else if (filesToken is JValue jValue && jValue.Type == JTokenType.String)
                            {
                                officerFiles = JArray.Parse(jValue.ToString());
                            }
                        }
                    }
                    catch { }

                    return Json(new
                    {
                        status = true,
                        corrigendumFields = corrigendumFieldsJson.ToString(),
                        application = result[0],
                        formDetails = formDetailsToken,
                        allowedForDetails,
                        formElements,
                        nextOfficer = nextOfficerDesignation + " " + officerArea,
                        columns,
                        data,
                        files = officerFiles,
                        isCurrentOfficer = canOfficerEdit,
                        isSanctioned,
                        corrigendumType = existingCorrigendum.Type,
                        userRole = officer.Role,
                        existingCorrigendumId = existingCorrigendum.Corrigendumid,
                        canEdit = canOfficerEdit,
                        message = canOfficerEdit ?
                            $"Found an existing {type} at your level. You can edit and forward it." :
                            $"Found an existing {type}. You can view but not edit it."
                    });
                }

                // Return for new corrigendum (no existing corrigendum found)
                return Json(new
                {
                    status = true,
                    application = result[0],
                    formDetails = formDetailsToken,
                    allowedForDetails,
                    formElements,
                    nextOfficer = nextOfficerDesignation + " " + officerArea,
                    isCurrentOfficer,
                    isSanctioned,
                    corrigendumType = type,
                    userRole = officer.Role,
                    existingCorrigendumId = (string?)null,
                    canEdit = false,
                    message = "Application found. You can issue a new corrigendum."
                });
            }
            catch (PostgresException ex)
            {
                Console.WriteLine($"Error in GetApplicationForCorrigendum: {ex.Message}, StackTrace: {ex.StackTrace}");
                return StatusCode(500, new
                {
                    status = false,
                    message = $"{ex.MessageText}"
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Unexpected error in GetApplicationForCorrigendum: {ex.Message}, StackTrace: {ex.StackTrace}");
                return StatusCode(500, new
                {
                    status = false,
                    message = "An unexpected error occurred. Please try again."
                });
            }
        }


        [HttpGet]
        public string GetCorrigendumApplications(
     string? scope,
     string? columnOrder,
     string? columnVisibility,
     string type,
     string applicationType,
     string Serviceid,
     int pageIndex = 0,
     int pageSize = 10,
     string? searchQuery = null)                       // ★ NEW
        {
            var officer = GetOfficerDetails();
            if (officer == null)
                return JsonConvert.SerializeObject(new
                {
                    data = new List<dynamic>(),
                    columns = new List<dynamic>(),
                    poolData = new List<dynamic>(),
                    totalRecords = 0
                });

            _logger.LogInformation(
                "----- GetCorrigendumApplications | Officer: {Officer} | Type: {Type} | Scope: {Scope} | Search: {Search} -----",
                officer.Role, applicationType, scope, searchQuery);

            var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == Convert.ToInt32(Serviceid));
            if (service == null)
                return JsonConvert.SerializeObject(new
                {
                    data = new List<dynamic>(),
                    columns = new List<dynamic>(),
                    poolData = new List<dynamic>(),
                    totalRecords = 0
                });

            List<dynamic> workflow;
            try
            {
                workflow = JsonConvert.DeserializeObject<List<dynamic>>(service.Officereditablefield!) ?? new();
            }
            catch (JsonException ex)
            {
                return JsonConvert.SerializeObject(new { error = $"Error parsing workflow: {ex.Message}" });
            }

            if (workflow.Count == 0)
                return JsonConvert.SerializeObject(new
                {
                    data = new List<dynamic>(),
                    columns = new List<dynamic>(),
                    poolData = new List<dynamic>(),
                    totalRecords = 0
                });

            dynamic authorities = workflow.FirstOrDefault(p => p.designation == officer.Role)!;

            var serviceLocation = ResolveServiceLocationFields(service.Formelement);
            bool serviceHasDistrict = serviceLocation.HasDistrict;
            bool serviceHasChildLocation = serviceLocation.HasChildLocation;
            string childLocationHeader = serviceLocation.ChildLocationHeader;

            List<dynamic> data = new();
            long totalRecords = 0;

            // ═══════════════════════════════════════════════════════════════════
            // BRANCH 1: SEARCH  — calls search_corrigendum_applications_for_officer
            // ═══════════════════════════════════════════════════════════════════
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                var trimmedSearch = searchQuery.Trim();

                // For "All" scope (export) we bypass paging by asking for a huge page.
                int effectivePageIndex = pageIndex;
                int effectivePageSize = pageSize;
                if (string.Equals(scope, "All", StringComparison.OrdinalIgnoreCase))
                {
                    effectivePageIndex = 0;
                    effectivePageSize = int.MaxValue;
                }

                var searchParameters = new[]
                {
            new NpgsqlParameter("@p_officer_access_level", NpgsqlDbType.Varchar) { Value = (object?)officer.AccessLevel ?? DBNull.Value },
            new NpgsqlParameter("@p_officer_access_code",  NpgsqlDbType.Integer) { Value = (object?)officer.AccessCode  ?? DBNull.Value },
            new NpgsqlParameter("@p_status",               NpgsqlDbType.Varchar) { Value = (object?)type              ?? DBNull.Value },
            new NpgsqlParameter("@p_type",                 NpgsqlDbType.Varchar) { Value = (object?)applicationType   ?? DBNull.Value },
            new NpgsqlParameter("@p_officer_role",         NpgsqlDbType.Varchar) { Value = (object?)officer.Role      ?? DBNull.Value },
            new NpgsqlParameter("@p_service_id",           NpgsqlDbType.Integer) { Value = Convert.ToInt32(Serviceid) },
            new NpgsqlParameter("@p_page_index",           NpgsqlDbType.Integer) { Value = effectivePageIndex },
            new NpgsqlParameter("@p_page_size",            NpgsqlDbType.Integer) { Value = effectivePageSize },
            new NpgsqlParameter("@p_search_query",         NpgsqlDbType.Varchar) { Value = trimmedSearch }
        };

                var searchResults = dbcontext.Database
                    .SqlQueryRaw<CorrigendumSearchResultDto>(
                        @"SELECT
                    corrigendumid,
                    referencenumber,
                    location::text              AS location,
                    corrigendumfields::text     AS corrigendumfields,
                    workflow::text              AS workflow,
                    currentplayer,
                    type,
                    history::text               AS history,
                    status,
                    createdat,
                    latest_wf_status,
                    latest_wf_designation,
                    latest_wf_completed_at,
                    location_flat::text         AS location_flat,
                    serviceid,
                    datatype,
                    applicantname,
                    divisionname,
                    districtname,
                    tehsilname,
                    totalrecords
                  FROM search_corrigendum_applications_for_officer(
                    @p_officer_access_level, @p_officer_access_code, @p_status,
                    @p_type, @p_officer_role, @p_service_id,
                    @p_page_index, @p_page_size, @p_search_query)",
                        searchParameters)
                    .ToList();

                totalRecords = searchResults.Count > 0 ? searchResults[0].Totalrecords : 0;

                // Lookup citizen applications for the paged reference numbers (needed for formDetails -> GetOfficerArea)
                var pageRefNumbers = searchResults
                    .Select(r => r.Referencenumber)
                    .Where(r => !string.IsNullOrEmpty(r))
                    .Distinct()
                    .ToList();

                var citizenApplications = dbcontext.CitizenApplications
                    .Where(ca => pageRefNumbers.Contains(ca.Referencenumber))
                    .ToDictionary(ca => ca.Referencenumber!, ca => ca);

                foreach (var r in searchResults)
                {
                    if (string.IsNullOrEmpty(r.Referencenumber)) continue;
                    if (!citizenApplications.TryGetValue(r.Referencenumber, out var citizenApp)) continue;

                    var formDetails = JsonConvert.DeserializeObject<dynamic>(citizenApp.Formdetails!);
                    var workFlow = JsonConvert.DeserializeObject<JArray>(r.Workflow ?? "[]") ?? new JArray();
                    var history = JArray.Parse(r.History ?? "[]");

                    // ── Officer designation / access level resolution (identical to no-search) ──
                    string creationOfficerDesignation = "Legacy Data";
                    string creationOfficerAccessLevel = "State";
                    if (workFlow.Count > 0 && workFlow[0] is JObject firstEntry)
                    {
                        creationOfficerDesignation = (string?)firstEntry["designation"] ?? "Legacy Data";
                        creationOfficerAccessLevel = (string?)firstEntry["accessLevel"] ?? "State";
                    }

                    int currentPlayer = r.Currentplayer;
                    string officerDesignation = "N/A";
                    string offierAccessLevel = "N/A";

                    if (currentPlayer >= 0 && currentPlayer < workFlow.Count && workFlow[currentPlayer] is JObject currentEntry)
                    {
                        officerDesignation = (string?)currentEntry["designation"] ?? "N/A";
                        offierAccessLevel = (string?)currentEntry["accessLevel"] ?? "N/A";
                    }
                    else if (workFlow.Count > 0)
                    {
                        var lastEntry = workFlow[workFlow.Count - 1] as JObject;
                        officerDesignation = (string?)lastEntry?["designation"] ?? "N/A";
                        offierAccessLevel = (string?)lastEntry?["accessLevel"] ?? "N/A";
                    }

                    var officerWithApplication = workFlow
                        .OfType<JObject>()
                        .FirstOrDefault(o => o["playerId"]?.Type == JTokenType.Integer
                                             && (int)o["playerId"]! == currentPlayer);

                    string? CurrentStatus = officerWithApplication != null
                        ? (string?)officerWithApplication["status"]
                        : (workFlow.Count > 0 ? (string?)workFlow[workFlow.Count - 1]?["status"] : "Legacy Data");

                    var firstAction = history.Count > 0 ? history[0] : null;
                    var lastAction = history.Count > 0 ? history[history.Count - 1] : null;
                    string actionTaker = firstAction != null ? (string?)firstAction["actionTaker"] ?? "System" : "System";

                    string currentOfficerArea = GetOfficerArea(offierAccessLevel, formDetails);
                    string officerArea = GetOfficerArea(creationOfficerAccessLevel, JObject.Parse(citizenApp.Formdetails!));

                    // ── Remarks ──
                    string creationRemarks = "N/A";
                    if (workFlow.Count > 0 && workFlow[0] is JObject creationStep && creationStep["remarks"] != null)
                        creationRemarks = creationStep["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(creationRemarks) && firstAction != null && firstAction["remarks"] != null)
                        creationRemarks = firstAction["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(creationRemarks)) creationRemarks = "N/A";

                    string currentRemarks = "N/A";
                    if (officerWithApplication != null && officerWithApplication["remarks"] != null)
                        currentRemarks = officerWithApplication["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(currentRemarks) && lastAction != null && lastAction["remarks"] != null)
                        currentRemarks = lastAction["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(currentRemarks)) currentRemarks = "N/A";

                    // ── District/Tehsil come straight from the SP ──
                    string districtName = r.Districtname ?? "N/A";
                    string tehsilName = r.Tehsilname ?? "N/A";

                    // ── customActions (same logic as no-search) ──
                    var customActions = new List<dynamic>();
                    var currentOfficer = workFlow
                        .OfType<JObject>()
                        .FirstOrDefault(o => o["designation"]?.Type == JTokenType.String
                                             && (string)o["designation"]! == officer.Role);

                    bool canPull = currentOfficer?["canPull"]?.Type == JTokenType.Boolean
                                && (bool)currentOfficer["canPull"]!;

                    if ((type == "forwarded" || type == "returned") && canPull)
                    {
                        customActions.Add(new
                        {
                            type = "Pull",
                            tooltip = "Pull",
                            color = "#10B981",
                            actionFunction = "pullCorrigendum"
                        });
                    }
                    else
                    {
                        var matchedItem = workFlow
                            .OfType<JObject>()
                            .FirstOrDefault(item => item["designation"]?.Type == JTokenType.String
                                                    && (string)item["designation"]! == officer.Role);

                        bool isToEdit = matchedItem != null
                            && (string?)matchedItem["status"] == "pending"
                            && matchedItem["playerId"]?.Type == JTokenType.Integer
                            && (int?)matchedItem["playerId"] == currentPlayer
                            && authorities != null
                            && (bool?)authorities!.canCorrigendum == true
                            && actionTaker != "Citizen";

                        string actionFunction = isToEdit
                            ? "handleEditCorrigendumApplication"
                            : r.Status == "Sanctioned"
                                ? "handleViewPdf"
                                : "handleViewCorrigendumApplication";

                        customActions.Add(new
                        {
                            type = r.Status?.ToLower() == "sanctioned" ? "View" : "handleViewCorrigendumApplication",
                            tooltip = "View",
                            corrigendumId = r.Corrigendumid,
                            color = "#10B981",
                            actionFunction,
                        });
                    }

                    data.Add(new
                    {
                        districtName,
                        tehsilName,
                        referenceNumber = r.Referencenumber,
                        applicationId = r.Corrigendumid,
                        createdBy = actionTaker == "Citizen"
                                            ? "Citizen"
                                            : creationOfficerDesignation + " " + officerArea,
                        creationRemarks,
                        applicantName = GetFieldValue("ApplicantName", formDetails),
                        currentlyWith = officerDesignation + " " + currentOfficerArea,
                        currentRemarks,
                        currentStatus = CurrentStatus?.ToLower() == "sanctioned" ? "Issued" : CurrentStatus,
                        creationDate = r.Createdat.ToString("dd MMM yyyy hh:mm:ss tt"),
                        applicationType,
                        serviceId = citizenApp.Serviceid,
                        customActions
                    });
                }
            }
            // ═══════════════════════════════════════════════════════════════════
            // BRANCH 2: NO SEARCH  — original path via get_corrigendum_by_location_access
            // ═══════════════════════════════════════════════════════════════════
            else
            {
                var parameters = new[]
                {
            new NpgsqlParameter("@officeraccesslevel", officer.AccessLevel),
            new NpgsqlParameter("@officeraccesscode",  officer.AccessCode),
            new NpgsqlParameter("@referencenumber",    DBNull.Value),
            new NpgsqlParameter("@status",             type),
            new NpgsqlParameter("@corrigendumid",      DBNull.Value),
            new NpgsqlParameter("@type",               applicationType),
            new NpgsqlParameter("@officerrole",        officer.Role)
        };

                var applications = dbcontext.Corrigendum
                    .FromSqlRaw("SELECT * FROM get_corrigendum_by_location_access(@officeraccesslevel, @officeraccesscode, @referencenumber, @status, @corrigendumid, @type, @officerrole)", parameters)
                    .ToList();

                var applicationReferenceNumbers = applications.Select(c => c.Referencenumber).ToList();
                var citizenApplications = dbcontext.CitizenApplications
                    .Where(ca => applicationReferenceNumbers.Contains(ca.Referencenumber))
                    .ToDictionary(ca => ca.Referencenumber!, ca => ca);

                var sortedData = applications.OrderBy(a =>
                {
                    var parts = a.Corrigendumid!.Split('/');
                    var numberPart = parts.Last();
                    return int.TryParse(numberPart, out int num) ? num : 0;
                }).ToList();

                totalRecords = sortedData.Count;

                List<Corrigendum> pagedData;
                if (string.Equals(scope, "All", StringComparison.OrdinalIgnoreCase))
                {
                    pagedData = sortedData;
                }
                else
                {
                    pagedData = sortedData
                        .Skip(pageIndex * pageSize)
                        .Take(pageSize)
                        .ToList();
                }

                // Batch lookup district/tehsil names
                var districtIds = pagedData
                    .Select(a => a.LocationFlat)
                    .Where(lf => !string.IsNullOrEmpty(lf))
                    .Select(lf => { try { return JObject.Parse(lf!)["District"]?.Value<int>(); } catch { return (int?)null; } })
                    .Where(id => id.HasValue)
                    .Distinct()
                    .ToList();

                var tehsilIds = pagedData
                    .Select(a => a.LocationFlat)
                    .Where(lf => !string.IsNullOrEmpty(lf))
                    .Select(lf => { try { return JObject.Parse(lf!)["Tehsil"]?.Value<int>(); } catch { return (int?)null; } })
                    .Where(id => id.HasValue)
                    .Distinct()
                    .ToList();

                var districtDict = dbcontext.District
                    .Where(d => districtIds.Contains(d.Districtid))
                    .ToDictionary(d => d.Districtid, d => d.Districtname);

                var tehsilDict = dbcontext.Tswotehsil
                .Where(t => t.Tehsilid.HasValue &&
                            tehsilIds.Contains(t.Tehsilid.Value))
                .ToDictionary(
                    t => t.Tehsilid!.Value,
                    t => t.Tehsilname
                );

                foreach (var application in pagedData)
                {
                    if (!citizenApplications.TryGetValue(application.Referencenumber!, out var citizenApp))
                        continue;

                    var formDetails = JsonConvert.DeserializeObject<dynamic>(citizenApp.Formdetails!);
                    var workFlow = JsonConvert.DeserializeObject<JArray>(application.Workflow!) ?? new JArray();
                    var history = JArray.Parse(application.History!) ?? new JArray();

                    string creationOfficerDesignation = "Legacy Data";
                    string creationOfficerAccessLevel = "State";
                    if (workFlow.Count > 0 && workFlow[0] is JObject firstEntry)
                    {
                        creationOfficerDesignation = (string?)firstEntry["designation"] ?? "Legacy Data";
                        creationOfficerAccessLevel = (string?)firstEntry["accessLevel"] ?? "State";
                    }

                    int currentPlayer = application.Currentplayer;
                    string officerDesignation = "N/A";
                    string offierAccessLevel = "N/A";

                    if (currentPlayer >= 0 && currentPlayer < workFlow.Count && workFlow[currentPlayer] is JObject currentEntry)
                    {
                        officerDesignation = (string?)currentEntry["designation"] ?? "N/A";
                        offierAccessLevel = (string?)currentEntry["accessLevel"] ?? "N/A";
                    }
                    else if (workFlow.Count > 0)
                    {
                        var lastEntry = workFlow[workFlow.Count - 1] as JObject;
                        officerDesignation = (string?)lastEntry?["designation"] ?? "N/A";
                        offierAccessLevel = (string?)lastEntry?["accessLevel"] ?? "N/A";
                    }

                    var officerWithApplication = workFlow
                        .OfType<JObject>()
                        .FirstOrDefault(o => o["playerId"]?.Type == JTokenType.Integer
                                             && (int)o["playerId"]! == application.Currentplayer);

                    string? CurrentStatus = officerWithApplication != null
                        ? (string?)officerWithApplication["status"]
                        : (workFlow.Count > 0 ? (string?)workFlow[workFlow.Count - 1]?["status"] : "Legacy Data");

                    var firstAction = history.Count > 0 ? history[0] : null;
                    var lastAction = history.Count > 0 ? history[history.Count - 1] : null;
                    string actionTaker = firstAction != null ? (string?)firstAction["actionTaker"] ?? "System" : "System";

                    string currentOfficerArea = GetOfficerArea(offierAccessLevel, formDetails);
                    string officerArea = GetOfficerArea(creationOfficerAccessLevel, JObject.Parse(citizenApp.Formdetails!));

                    string creationRemarks = "N/A";
                    if (workFlow.Count > 0 && workFlow[0] is JObject creationStep && creationStep["remarks"] != null)
                        creationRemarks = creationStep["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(creationRemarks) && firstAction != null && firstAction["remarks"] != null)
                        creationRemarks = firstAction["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(creationRemarks)) creationRemarks = "N/A";

                    string currentRemarks = "N/A";
                    if (officerWithApplication != null && officerWithApplication["remarks"] != null)
                        currentRemarks = officerWithApplication["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(currentRemarks) && lastAction != null && lastAction["remarks"] != null)
                        currentRemarks = lastAction["remarks"]!.ToString();
                    if (string.IsNullOrWhiteSpace(currentRemarks)) currentRemarks = "N/A";

                    string districtName = "N/A";
                    string tehsilName = "N/A";
                    if (!string.IsNullOrEmpty(application.LocationFlat))
                    {
                        try
                        {
                            var locFlat = JObject.Parse(application.LocationFlat);
                            if (locFlat["District"] != null && int.TryParse(locFlat["District"]!.ToString(), out int distId) && districtDict.TryGetValue(distId, out var dName))
                                districtName = dName!;

                            if (locFlat["Tehsil"] != null && int.TryParse(locFlat["Tehsil"]!.ToString(), out int tehsilId) && tehsilDict.TryGetValue(tehsilId, out var tName))
                                tehsilName = tName!;
                        }
                        catch { }
                    }

                    var customActions = new List<dynamic>();
                    var currentOfficer = workFlow
                        .OfType<JObject>()
                        .FirstOrDefault(o => o["designation"]?.Type == JTokenType.String
                                             && (string)o["designation"]! == officer.Role);

                    bool canPull = currentOfficer?["canPull"]?.Type == JTokenType.Boolean
                                && (bool)currentOfficer["canPull"]!;

                    if ((type == "forwarded" || type == "returned") && canPull)
                    {
                        customActions.Add(new
                        {
                            type = "Pull",
                            tooltip = "Pull",
                            color = "#10B981",
                            actionFunction = "pullCorrigendum"
                        });
                    }
                    else
                    {
                        var matchedItem = workFlow
                            .OfType<JObject>()
                            .FirstOrDefault(item => item["designation"]?.Type == JTokenType.String
                                                    && (string)item["designation"]! == officer.Role);

                        bool isToEdit = matchedItem != null
                            && (string?)matchedItem["status"] == "pending"
                            && matchedItem["playerId"]?.Type == JTokenType.Integer
                            && (int?)matchedItem["playerId"] == application.Currentplayer
                            && authorities != null
                            && (bool?)authorities!.canCorrigendum == true
                            && actionTaker != "Citizen";

                        string actionFunction = isToEdit
                            ? "handleEditCorrigendumApplication"
                            : application.Status == "Sanctioned"
                                ? "handleViewPdf"
                                : "handleViewCorrigendumApplication";

                        customActions.Add(new
                        {
                            type = application.Status?.ToLower() == "sanctioned" ? "View" : "handleViewCorrigendumApplication",
                            tooltip = "View",
                            corrigendumId = application.Corrigendumid,
                            color = "#10B981",
                            actionFunction,
                        });
                    }

                    data.Add(new
                    {
                        districtName,
                        tehsilName,
                        referenceNumber = application.Referencenumber,
                        applicationId = application.Corrigendumid,
                        createdBy = actionTaker == "Citizen"
                                            ? "Citizen"
                                            : creationOfficerDesignation + " " + officerArea,
                        creationRemarks,
                        applicantName = GetFieldValue("ApplicantName", formDetails),
                        currentlyWith = officerDesignation + " " + currentOfficerArea,
                        currentRemarks,
                        currentStatus = CurrentStatus?.ToLower() == "sanctioned" ? "Issued" : CurrentStatus,
                        creationDate = application.Createdat.ToString("dd MMM yyyy hh:mm:ss tt"),
                        applicationType,
                        serviceId = citizenApp.Serviceid,
                        customActions
                    });
                }
            }

            // ═══════════════════════════════════════════════════════════════════
            // Columns — same shape for both branches
            // ═══════════════════════════════════════════════════════════════════
            List<dynamic> columns = new()
    {
        new { accessorKey = "referenceNumber", header = "Reference Number" },
        new { accessorKey = "applicationId",   header = applicationType + " Id" },
        new { accessorKey = "createdBy",       header = "Creation Officer" },
        new { accessorKey = "creationRemarks", header = "Creation Remarks" },
        new { accessorKey = "applicantName",   header = "Applicant Name" },
        new { accessorKey = "currentlyWith",   header = "Currently With" },
        new { accessorKey = "currentRemarks",  header = "Current Remarks" },
        new { accessorKey = "currentStatus",   header = "Current Status" },
        new { accessorKey = "creationDate",    header = applicationType + " Creation Date" },
        new { accessorKey = "applicationType", header = "Application Type" }
    };

            if (officer.AccessLevel == "State")
            {
                columns.Insert(0, new { accessorKey = "districtName", header = "District" });
                if (serviceHasChildLocation)
                    columns.Insert(1, new { accessorKey = "tehsilName", header = childLocationHeader });
            }
            else if (officer.AccessLevel == "Division")
            {
                if (serviceHasDistrict)
                    columns.Insert(0, new { accessorKey = "districtName", header = "District" });
                if (serviceHasChildLocation)
                    columns.Insert(1, new { accessorKey = "tehsilName", header = childLocationHeader });
            }
            else if (officer.AccessLevel == "District")
            {
                if (serviceHasChildLocation)
                    columns.Insert(0, new { accessorKey = "tehsilName", header = childLocationHeader });
            }

            return JsonConvert.SerializeObject(new
            {
                data,
                columns,
                poolData = new List<dynamic>(),
                totalRecords
            });
        }

        [HttpGet]
        public IActionResult GetCorrigendumApplication(string? referenceNumber = null, string? corrigendumId = null, string? type = null)
        {
            if (string.IsNullOrEmpty(corrigendumId))
            {
                return BadRequest("Corrigendum number is required.");
            }

            var officer = GetOfficerDetails();
            if (officer == null)
            {
                return Unauthorized();
            }

            var parameters = new[]
            {
        new NpgsqlParameter("@officeraccesslevel", officer.AccessLevel),
        new NpgsqlParameter("@officeraccesscode", officer.AccessCode),
        new NpgsqlParameter("@referencenumber", (object?)referenceNumber ?? DBNull.Value),
        new NpgsqlParameter("@status", DBNull.Value),
        new NpgsqlParameter("@corrigendumid", (object?)corrigendumId ?? DBNull.Value),
        new NpgsqlParameter("@type", (object?)type ?? DBNull.Value),
        new NpgsqlParameter("@officerrole", officer.Role)
    };

            bool isParentAppLegacy = !string.IsNullOrEmpty(referenceNumber) && referenceNumber.StartsWith("JK-SW-PNS");
            bool isCorrigendumLegacy = false;

            var corrigendumApplication = dbcontext.Corrigendum
            .FromSqlRaw(
                @"SELECT * 
        FROM get_corrigendum_by_location_access(
            @officeraccesslevel,
            @officeraccesscode,
            @referencenumber,
            @status,
            @corrigendumid,
            @type,
            @officerrole
        )",
                parameters
            )
            .AsNoTracking()
            .FirstOrDefault();

            _logger.LogInformation("Corrigendum Application: {@CorrigendumApplication}", corrigendumApplication);

            if (corrigendumApplication == null)
            {
                return NotFound("Corrigendum application not found.");
            }

            isCorrigendumLegacy = string.Equals(corrigendumApplication.Datatype, "legacy", StringComparison.OrdinalIgnoreCase);
            referenceNumber = corrigendumApplication.Referencenumber;

            List<dynamic>? history = string.IsNullOrEmpty(corrigendumApplication.History)
                ? []
                : JsonConvert.DeserializeObject<List<dynamic>>(corrigendumApplication.History);

            var application = dbcontext.CitizenApplications.FirstOrDefault(ca => ca.Referencenumber == referenceNumber);
            if (application == null)
            {
                return NotFound("Citizen application not found.");
            }

            var formDetails = JObject.Parse(application.Formdetails!);
            bool noaction = true;
            dynamic? sanctionOfficer = null;

            var applicationWorkFlow = string.IsNullOrEmpty(application.Workflow)
                ? null
                : JsonConvert.DeserializeObject<JArray>(application.Workflow);

            if (!isParentAppLegacy)
            {
                UpdateWorkflowFlags(applicationWorkFlow!, application.Currentplayer ?? 0, officer.Role);
            }
            application.Workflow = JsonConvert.SerializeObject(applicationWorkFlow);

            var corrigendumWorkFlow = string.IsNullOrEmpty(corrigendumApplication.Workflow)
                ? null
                : JsonConvert.DeserializeObject<JArray>(corrigendumApplication.Workflow);

            if (!isCorrigendumLegacy && corrigendumWorkFlow != null)
            {
                UpdateWorkflowFlags(corrigendumWorkFlow, corrigendumApplication.Currentplayer, officer.Role);
            }
            corrigendumApplication.Workflow = JsonConvert.SerializeObject(corrigendumWorkFlow);

            // ✅ FIX: Explicitly tell EF Core to track and update this untracked entity
            dbcontext.Corrigendum.Update(corrigendumApplication);
            dbcontext.SaveChanges();

            if (applicationWorkFlow != null)
            {
                foreach (var item in applicationWorkFlow)
                {
                    if (item["status"]?.ToString() == "sanctioned")
                    {
                        sanctionOfficer = item;
                    }
                }
            }

            List<JObject>? Officer = string.IsNullOrEmpty(corrigendumApplication.Workflow)
                ? null
                : JsonConvert.DeserializeObject<List<JObject>>(corrigendumApplication.Workflow);

            if (!isCorrigendumLegacy)
            {
                if (Officer == null || corrigendumApplication.Currentplayer < 0 || corrigendumApplication.Currentplayer >= Officer.Count)
                {
                    return BadRequest("Invalid workflow or current player index.");
                }
            }

            if (!isCorrigendumLegacy)
            {
                var currentOfficer = Officer![corrigendumApplication.Currentplayer];
                if (currentOfficer["designation"]?.ToString() != officer.Role ||
                    (currentOfficer["designation"]?.ToString() == officer.Role && currentOfficer["status"]?.ToString() != "pending"))
                {
                    noaction = false;
                }
            }

            var corrigendumFields = string.IsNullOrEmpty(corrigendumApplication.Corrigendumfields)
                ? null
                : JsonConvert.DeserializeObject<JObject>(corrigendumApplication.Corrigendumfields);

            string remarks = corrigendumFields?["remarks"]?.ToString() ?? "";

            List<dynamic> actions = [new { label = "Reject", value = "reject" }];

            if (!isCorrigendumLegacy)
            {
                var currentOfficer = Officer![corrigendumApplication.Currentplayer];

                if (Convert.ToInt32(currentOfficer["playerId"]) > 0)
                {
                    var prevOfficer = Officer[corrigendumApplication.Currentplayer - 1];
                    string prevOfficerDesignation = (string)prevOfficer["designation"]!;
                    string prevOfficerAccessLevel = (string)prevOfficer["accessLevel"]!;
                    string officerArea = GetOfficerArea(prevOfficerAccessLevel, formDetails);

                    actions.Add(new { label = $"Return to {prevOfficerDesignation} {officerArea}", value = "return" });
                    if (sanctionOfficer == null && type == "Correction")
                    {
                        actions.Add(new { label = $"Verify", value = "verified" });
                    }
                }

                bool suppressForwardForCorrection = sanctionOfficer == null
                    && type == "Correction"
                    && Officer.Count <= corrigendumApplication.Currentplayer + 2;

                if (sanctionOfficer != null &&
                    sanctionOfficer!["designation"]?.ToString() == currentOfficer["designation"]?.ToString())
                {
                    actions.Add(new { label = $"Issue {type}", value = "sanction" });
                }
                else if (Officer.Count > corrigendumApplication.Currentplayer + 1 && !suppressForwardForCorrection)
                {
                    var nextOfficer = Officer[corrigendumApplication.Currentplayer + 1];
                    string nextOfficerDesignation = (string)nextOfficer["designation"]!;
                    string nextOfficerAccessLevel = (string)nextOfficer["accessLevel"]!;
                    string officerArea = GetOfficerArea(nextOfficerAccessLevel, formDetails);

                    actions.Add(new { label = $"Forward to {nextOfficerDesignation} {officerArea}", value = "forward" });
                }
            }

            List<dynamic> columns = [
                new { accessorKey = "sno", header = "S.No." },
        new { accessorKey = "actionTaker", header = "Action Taker" },
        new { accessorKey = "actionTaken", header = "Action Taken" },
        new { accessorKey = "remarks", header = "Remarks" },
        new { accessorKey = "actionTakenOn", header = "Action Taken On" },
        ];

            var data = new List<dynamic>();
            int index = 1;
            string roleShort = "";

            if (history != null)
            {
                foreach (var item in history)
                {
                    string officerName = item["officer"]?.ToString() ?? item["actionTaker"]?.ToString() ?? "Unknown";
                    string status = item["status"]?.ToString() ?? "Unknown";
                    string historyRemarks = item["remarks"]?.ToString() ?? "";
                    string actionTakenOn = item["actionTakenOn"]?.ToString() ?? "";

                    if (!officerName.Contains("Citizen"))
                    {
                        string[] words = officerName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        string firstThreeWords = string.Join(" ", words.Take(4));
                        _logger.LogInformation($"Officer Name: {officerName} First Three Words: {firstThreeWords}");

                        var designation = dbcontext.Officersdesignations
                            .FirstOrDefault(od => od.Designation == firstThreeWords);

                        roleShort = designation?.Designationshort ?? "Unknown";
                        _logger.LogInformation($"Role Short: {roleShort}");
                    }

                    data.Add(new
                    {
                        sno = index,
                        actionTaker = officerName,
                        actionTaken = status,
                        remarks = historyRemarks,
                        actionTakenOn,
                    });
                    index++;
                }
            }

            if (!isCorrigendumLegacy)
            {
                var formdetails = JObject.Parse(application.Formdetails!);
                foreach (var item in JsonConvert.DeserializeObject<List<dynamic>>(corrigendumApplication.Workflow)!)
                {
                    if (item["status"] == "pending")
                    {
                        data.Add(new
                        {
                            sno = index,
                            actionTaker = item["designation"] + " " + GetOfficerArea(item["accessLevel"].ToString(), formdetails),
                            actionTaken = item["status"],
                            remarks = item["remarks"],
                            actionTakenOn = item["completedAt"]
                        });
                        break;
                    }
                }
            }

            List<dynamic> fieldColumns = [
                new { accessorKey = "formField", header = "Description" },
        new { accessorKey = "oldvalue", header = "As Existing" },
        new { accessorKey = "newvalue", header = $"{(type == "Amendment" ? "As Updated" : "As Corrected")}" },
    ];

            var fieldsData = new List<dynamic>();
            var stack = new Stack<(string path, JToken field)>();

            if (corrigendumFields != null)
            {
                foreach (var item in corrigendumFields)
                {
                    if (item.Key != "remarks" && item.Key != "Files" && item.Value is JObject)
                    {
                        stack.Push((item.Key, item.Value));
                    }
                }
            }

            while (stack.Count > 0)
            {
                var (path, field) = stack.Pop();
                string header = Regex.Replace(path, "(\\B[A-Z])", " $1");

                string oldValue = field["old_value"]?.ToString() ?? "";
                string newValue = field["new_value"]?.ToString() ?? "";

                if (path.IndexOf("Date", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (DateTime.TryParse(oldValue, out DateTime oldDt))
                        oldValue = oldDt.ToString("dd MMM yyyy");

                    if (DateTime.TryParse(newValue, out DateTime newDt))
                        newValue = newDt.ToString("dd MMM yyyy");
                }

                fieldsData.Add(new
                {
                    formField = header,
                    oldvalue = oldValue,
                    newvalue = newValue
                });

                var additionalValues = field["additional_values"];
                if (additionalValues != null && additionalValues is JObject nested)
                {
                    foreach (var nestedItem in nested)
                    {
                        string nestedPath = $"{path}.{nestedItem.Key}";
                        stack.Push((nestedPath, nestedItem.Value)!);
                    }
                }
            }

            var corFiles = corrigendumFields?["Files"] as JObject;
            _logger.LogInformation($"Cor Files: {corFiles}");

            var allFiles = corFiles?
                .Properties()
                .SelectMany(p => p.Value is JArray arr
                    ? arr.Select(f => f?.ToString()).Where(f => !string.IsNullOrWhiteSpace(f))
                    : Enumerable.Empty<string>())
                .ToList() ?? new List<string>()!;

            if (!allFiles.Any())
            {
                allFiles.Add("NO FILES");
            }

            _logger.LogInformation($"All Files: {string.Join(", ", allFiles)}");

            return Json(new
            {
                data,
                columns,
                fieldColumns,
                fieldsData,
                canTakeAction = !isCorrigendumLegacy && noaction,
                actions,
                remarks,
                corrigendumApplication.Corrigendumid,
                files = allFiles
            });
        }
    }
}
