using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;
using System.Data;
using System.Text;
using System.Xml;
using Formatting = Newtonsoft.Json.Formatting;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Authorization;
using Npgsql;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace SahayataNidhi.Controllers.Officer
{
    public partial class OfficerController : Controller
    {
        public class UpdatePoolRequest
        {
            public int Serviceid { get; set; }
            public List<string> List { get; set; } = new();
        }
        [HttpPost]
        public async Task<IActionResult> UpdatePool([FromBody] UpdatePoolRequest req)
        {
            // ── Guard 1: reject bad Serviceid BEFORE touching the DB ───────────
            if (req == null || req.Serviceid <= 0)
            {
                _logger.LogWarning("UpdatePool: invalid Serviceid={Svc}", req?.Serviceid);
                return Json(new { status = false, message = "Invalid Serviceid." });
            }

            var Serviceid = req.Serviceid;

            var officer = GetOfficerDetails();
            if (officer == null)
            {
                _logger.LogWarning("UpdatePool: officer null (auth/session)");
                return Json(new { status = false, message = "Officer not found." });
            }

            // ── Normalise the incoming list (trim, drop blanks, dedupe) ────────
            var incoming = (req.List ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            _logger.LogInformation(
                "UpdatePool: Svc={Svc} Role={Role} Level={Level} Code={Code} Incoming={Count}",
                Serviceid, officer.Role, officer.AccessLevel, officer.AccessCode, incoming.Count);

            if (incoming.Count == 0)
                return Json(new { status = false, message = "Empty list payload." });

            await using var tx = await dbcontext.Database.BeginTransactionAsync();
            try
            {
                // ── 1. Match FIRST. Only refs that belong to THIS service
                //       ever reach the pool list. ────────────────────────────
                var apps = await dbcontext.CitizenApplications
                    .Where(ca => incoming.Contains(ca.Referencenumber) && ca.Serviceid == Serviceid)
                    .ToListAsync();

                if (apps.Count == 0)
                {
                    await tx.RollbackAsync();
                    _logger.LogWarning(
                        "UpdatePool: 0 apps matched. Svc={Svc} Incoming={List}",
                        Serviceid, string.Join(",", incoming));
                    return Json(new
                    {
                        status = false,
                        message = "No matching applications for this service.",
                    });
                }

                var refsToStore = apps.Select(a => a.Referencenumber).ToList();

                // ── 2. Atomic pool upsert with only the refs that actually exist ─
                var rows = dbcontext.Database.ExecuteSqlRaw(
                    @"INSERT INTO ""pool"" (""serviceid"", ""accesslevel"", ""accesscode"", ""listtype"", ""list"")
              VALUES ({0}, {1}, {2}, 'Pool', {3}::jsonb)
              ON CONFLICT (""serviceid"", ""accesslevel"", ""accesscode"", ""listtype"")
              DO UPDATE SET ""list"" = COALESCE(
                  (SELECT jsonb_agg(DISTINCT elem)
                     FROM jsonb_array_elements_text(
                           COALESCE(""pool"".""list"", '[]'::jsonb) || EXCLUDED.""list""
                         ) AS t(elem)),
                  '[]'::jsonb)",
                    Serviceid,
                    officer.AccessLevel!,
                    officer.AccessCode ?? 0,
                    JsonConvert.SerializeObject(refsToStore));

                _logger.LogInformation(
                    "UpdatePool: pool upsert affected {Rows} row(s) for Svc={Svc} Level={Level} Code={Code}",
                    rows, Serviceid, officer.AccessLevel, officer.AccessCode);

                // ── 3. Mutate workflow + workflow_map + history ───────────────
                var timestamp = DateTime.Now.ToString(
                    "dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture);

                int updated = 0;
                foreach (var app in apps)
                {
                    int cp = app.Currentplayer ?? 0;
                    bool touched = false;

                    // 3a. workflow (array) — match by playerId, fall back to index
                    if (!string.IsNullOrEmpty(app.Workflow))
                    {
                        try
                        {
                            var players = JArray.Parse(app.Workflow);

                            JObject? current = players
                                .OfType<JObject>()
                                .FirstOrDefault(p => p["playerId"]?.Value<int?>() == cp)!;

                            if (current == null && cp >= 0 && cp < players.Count)
                                current = players[cp] as JObject;

                            if (current != null)
                            {
                                current["status"] = "pushedtopool";
                                current["completedAt"] = timestamp;
                                current["canPull"] = false;
                                app.Workflow = players.ToString(Formatting.None);
                                touched = true;
                            }
                            else
                            {
                                _logger.LogWarning(
                                    "UpdatePool: {Ref} — no workflow entry for currentplayer={Cp}",
                                    app.Referencenumber, cp);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "UpdatePool: bad Workflow JSON for {Ref}", app.Referencenumber);
                        }
                    }

                    // 3b. workflow_map (object keyed by designation) — same match
                    if (!string.IsNullOrEmpty(app.WorkflowMap))
                    {
                        try
                        {
                            var map = JObject.Parse(app.WorkflowMap);

                            JObject entry = map.Properties()
                                .Select(p => p.Value)
                                .OfType<JObject>()
                                .FirstOrDefault(v => v["playerId"]?.Value<int?>() == cp)!;

                            if (entry == null && !string.IsNullOrEmpty(officer.Role)
                                && map[officer.Role] is JObject byRole)
                            {
                                entry = byRole;
                            }

                            if (entry != null)
                            {
                                entry["status"] = "pushedtopool";
                                entry["completedAt"] = timestamp;
                                entry["canPull"] = false;
                                app.WorkflowMap = map.ToString(Formatting.None);
                                touched = true;
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "UpdatePool: bad WorkflowMap JSON for {Ref}", app.Referencenumber);
                        }
                    }

                    if (!touched)
                    {
                        // Pool row already wrote this ref. The app will show in the
                        // pool view; workflowstatus column may be stale but the push
                        // itself is not lost.
                        _logger.LogWarning(
                            "UpdatePool: {Ref} matched but no workflow/workflow_map was mutable",
                            app.Referencenumber);
                        continue;
                    }

                    app.LatestWfStatus = "pushedtopool";

                    dbcontext.Actionhistory.Add(new Actionhistory
                    {
                        Referencenumber = app.Referencenumber,
                        Actiontaken = "PushToPool",
                        Actiontaker = officer.Role ?? "Unknown",
                        Remarks = "",
                        Locationlevel = officer.AccessLevel ?? "State",
                        Locationvalue = officer.AccessCode ?? 0,
                        Actiontakendate = timestamp,
                    });
                    updated++;
                }

                await dbcontext.SaveChangesAsync();
                await tx.CommitAsync();

                return Json(new
                {
                    status = true,
                    serviceid = Serviceid,
                    requested = incoming.Count,
                    matched = apps.Count,
                    updated,
                });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                _logger.LogError(ex,
                    "UpdatePool FAILED | Svc={Svc} Role={Role}",
                    Serviceid, officer.Role);
                return Json(new { status = false, message = "Failed to push to pool." });
            }
        }

        [HttpPost]
        public async Task<IActionResult> RemoveFromPool(int Serviceid, string list)
        {
            var officer = GetOfficerDetails();
            if (officer == null)
                return Json(new { status = false, response = "Officer not found" });

            // ── 1. Parse refs to remove ────────────────────────────────────────
            List<string> itemsToRemove;
            try
            {
                itemsToRemove = string.IsNullOrWhiteSpace(list)
                    ? new List<string>()
                    : JsonConvert.DeserializeObject<List<string>>(list) ?? new List<string>();
            }
            catch
            {
                return Json(new { status = false, response = "Invalid list payload." });
            }

            itemsToRemove = itemsToRemove
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList();

            if (itemsToRemove.Count == 0)
                return Json(new { status = true, removed = 0, message = "No items provided to remove." });

            if (itemsToRemove.Count > 100)
                return Json(new { status = false, response = "Too many items in one request (max 100)." });

            // ── 2. Build atomic SQL: list = list - ref1 - ref2 - ... ──────────
            //    jsonb '-' removes each matching string element. Row-locked, so a
            //    concurrent PushToPool append on the same row cannot be lost.
            var sb = new StringBuilder();
            sb.Append(@"UPDATE ""pool"" SET ""list"" = COALESCE(""list"", '[]'::jsonb)");

            var parameters = new object[itemsToRemove.Count + 3];
            parameters[0] = Serviceid;
            parameters[1] = officer.AccessLevel ?? "State";        // ← null-safe
            parameters[2] = officer.AccessCode ?? 0;               // ← null-safe

            for (int i = 0; i < itemsToRemove.Count; i++)
            {
                sb.Append($" - {{{i + 3}}}::text");
                parameters[i + 3] = itemsToRemove[i];
            }

            sb.Append(@" WHERE ""serviceid"" = {0}
                   AND ""listtype""  = 'Pool'
                   AND ""accesslevel"" = {1}
                   AND ""accesscode""  = {2}");

            // ── 3. Atomic commit: pool removal + workflow reset together ──────
            await using var tx = await dbcontext.Database.BeginTransactionAsync();
            try
            {
                int removedRow = await dbcontext.Database.ExecuteSqlRawAsync(
                    sb.ToString(), parameters);

                // ── 4. Flip latest_wf_status for the apps being removed ───────
                //    NOTE: the original had `&& ca.LatestWfDesignation == officer.Role`.
                //    That filter is wrong for shared pools — the pool row is keyed by
                //    (serviceid, accesslevel, accesscode), so every officer at that
                //    level+code shares it. If DSWO pushed an app and DC later pulls it
                //    out, the designation filter would block the status reset and
                //    leave the app stuck as `pushedtopool` (a reverse orphan).
                //    Dropping the filter is safe because any app in THIS pool was
                //    legitimately pushed by an officer at this level+code.
                var appsToReset = await dbcontext.CitizenApplications
                    .Where(ca => itemsToRemove.Contains(ca.Referencenumber)
                              && ca.Serviceid == Serviceid
                              && ca.LatestWfStatus == "pushedtopool")
                    .ToListAsync();

                var timestamp = DateTime.Now.ToString(
                                                         "dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture);

                foreach (var app in appsToReset)
                {
                    var wf = JArray.Parse(string.IsNullOrWhiteSpace(app.Workflow) ? "[]" : app.Workflow);

                    var currentEntry = wf.OfType<JObject>()
                        .FirstOrDefault(e => e.Value<int?>("playerId") == app.Currentplayer);

                    if (currentEntry != null)
                    {
                        currentEntry["status"] = "pending";
                        app.Workflow = wf.ToString(Formatting.None);

                        dbcontext.Actionhistory.Add(new Actionhistory
                        {
                            Referencenumber = app.Referencenumber,
                            Actiontaken = "Returned to Inbox",
                            Actiontaker = officer.Role ?? "Unknown",
                            Remarks = "Returned To Inbox",
                            Locationlevel = officer.AccessLevel ?? "State",
                            Locationvalue = officer.AccessCode ?? 0,
                            Actiontakendate = timestamp,
                        });
                    }
                    else
                    {
                        _logger.LogWarning(
                            "RemoveFromPool: {Ref} — no workflow entry for currentplayer={Cp}; " +
                            "pool row updated but workflow NOT reset (reverse orphan).",
                            app.Referencenumber, app.Currentplayer);
                    }
                }

                await dbcontext.SaveChangesAsync();
                await tx.CommitAsync();

                _logger.LogInformation(
                    "RemoveFromPool | Service: {ServiceId} | Officer: {Role} ({Code}) | " +
                    "Requested: {Requested} | RowUpdated: {RowUpdated} | ResetToPending: {Reset}",
                    Serviceid, officer.Role, officer.AccessCode,
                    itemsToRemove.Count, removedRow, appsToReset.Count);
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                _logger.LogError(ex,
                    "RemoveFromPool FAILED | Service: {ServiceId} | Officer: {Role} | Count: {Count}",
                    Serviceid, officer.Role, itemsToRemove.Count);
                return Json(new { status = false, response = "Failed to remove from pool." });
            }

            return Json(new
            {
                status = true,
                Serviceid,
                removed = itemsToRemove.Count,
                message = $"{itemsToRemove.Count} application(s) removed from pool and returned to inbox."
            });
        }


        [HttpPost]
        public async Task<IActionResult> UpdatePdf([FromForm] IFormCollection form)
        {
            _logger.LogInformation($"Form: {form} ApplicationID: {form["applicationId"]}");

            if (form == null || !form.Files.Any() || string.IsNullOrEmpty(form["applicationId"]))
            {
                return BadRequest(new { status = false, response = "Missing form data." });
            }

            var signedPdf = form.Files["signedPdf"];
            var applicationId = form["applicationId"].ToString();

            if (signedPdf == null || signedPdf.Length == 0)
            {
                return BadRequest(new { status = false, response = "No file uploaded." });
            }

            try
            {
                string fileName = applicationId.Replace("/", "_") + "_SanctionLetter.pdf";

                using var memoryStream = new MemoryStream();
                await signedPdf.CopyToAsync(memoryStream);
                var fileData = memoryStream.ToArray();

                var existingFile = await dbcontext.Userdocuments
                    .FirstOrDefaultAsync(f => f.Filename == fileName);

                if (existingFile != null)
                {
                    existingFile.Filedata = fileData;
                    existingFile.Filetype = "application/pdf";
                    existingFile.Updatedat = DateTime.Now;
                }
                else
                {
                    dbcontext.Userdocuments.Add(new Userdocuments
                    {
                        Filename = fileName,
                        Filedata = fileData,
                        Filetype = "application/pdf",
                        Updatedat = DateTime.Now
                    });
                }

                await dbcontext.SaveChangesAsync();

                return Json(new { status = true, path = fileName });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { status = false, response = $"An error occurred while updating the sanction letter: {ex.Message}" });
            }
        }

        // ─────────────────────────────────────────────────────────
        // Applies a corrigendum's field changes (and removals) to
        // the citizen application's formdetails JSON.
        //
        // serviceFormElementsJson is optional — when supplied, fields
        // that don't yet exist in formdetails (reverse transition, e.g.
        // PERMANENT → TEMPORARY re-adding IfTemporaryDisabilityUdid…)
        // will be ADDED under their parent.
        // ─────────────────────────────────────────────────────────
        private bool ApplyCorrigendumFieldsToFormDetails(
            JObject formDetails,
            JObject corrigendumFields,
            string referenceNumber,
            string? serviceFormElementsJson = null)
        {
            bool changed = false;

            JArray? formElements = null;
            if (!string.IsNullOrEmpty(serviceFormElementsJson))
            {
                try { formElements = JArray.Parse(serviceFormElementsJson); }
                catch { /* ignore — add-fallback disabled */ }
            }

            foreach (var prop in corrigendumFields.Properties())
            {
                if (prop.Name == "Files" || prop.Name == "RemovedFields")
                    continue;

                if (prop.Value is not JObject fieldObj) continue;

                var newValueToken = fieldObj["new_value"];
                if (newValueToken == null || newValueToken.Type == JTokenType.Null)
                    continue;

                var fieldType = fieldObj["type"]?.ToString();

                if (UpdateFieldValueInFormDetails(formDetails, prop.Name, newValueToken, fieldType!))
                {
                    changed = true;
                }
                else if (formElements != null &&
                         AddFieldToFormDetails(formDetails, prop.Name, newValueToken, formElements))
                {
                    changed = true;
                }
            }

            if (corrigendumFields["RemovedFields"] is JObject removedFields)
            {
                foreach (var r in removedFields.Properties())
                {
                    if (RemoveFieldFromFormDetails(formDetails, r.Name))
                        changed = true;
                }
            }

            return changed;
        }

        private bool UpdateFieldValueInFormDetails(
            JObject formDetails,
            string fieldName,
            JToken newValue,
            string? fieldType = null)
        {
            foreach (var sectionProp in formDetails.Properties())
            {
                if (sectionProp.Value is not JArray section) continue;

                foreach (var item in section.OfType<JObject>())
                {
                    if (item["name"]?.ToString() == fieldName)
                    {
                        if (fieldType == "enclosure")
                            item["File"] = newValue.DeepClone();
                        else
                            item["value"] = newValue.DeepClone();
                        return true;
                    }

                    if (item["additionalFields"] is JArray adds)
                    {
                        foreach (var add in adds.OfType<JObject>())
                        {
                            if (add["name"]?.ToString() != fieldName) continue;
                            if (fieldType == "enclosure")
                                add["File"] = newValue.DeepClone();
                            else
                                add["value"] = newValue.DeepClone();
                            return true;
                        }
                    }

                    if (item["conditionalAdditionalFields"] is JArray conditional)
                    {
                        foreach (var add in conditional.OfType<JObject>())
                        {
                            if (add["name"]?.ToString() != fieldName) continue;
                            if (fieldType == "enclosure")
                                add["File"] = newValue.DeepClone();
                            else
                                add["value"] = newValue.DeepClone();
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private bool RemoveFieldFromFormDetails(JObject formDetails, string fieldName)
        {
            bool removed = false;

            foreach (var sectionProp in formDetails.Properties())
            {
                if (sectionProp.Value is not JArray section) continue;

                for (int i = section.Count - 1; i >= 0; i--)
                {
                    if (section[i] is not JObject item) continue;

                    if (item["name"]?.ToString() == fieldName)
                    {
                        section.RemoveAt(i);
                        removed = true;
                        continue;
                    }

                    if (item["additionalFields"] is JArray adds)
                    {
                        for (int j = adds.Count - 1; j >= 0; j--)
                        {
                            if (adds[j]?["name"]?.ToString() == fieldName)
                            {
                                adds.RemoveAt(j);
                                removed = true;
                            }
                        }
                    }

                    if (item["conditionalAdditionalFields"] is JArray conditional)
                    {
                        for (int j = conditional.Count - 1; j >= 0; j--)
                        {
                            if (conditional[j]?["name"]?.ToString() == fieldName)
                            {
                                conditional.RemoveAt(j);
                                removed = true;
                            }
                        }
                    }
                }
            }

            return removed;
        }

        private bool AddFieldToFormDetails(
            JObject formDetails,
            string fieldName,
            JToken newValue,
            JArray formElements)
        {
            string? parentFieldName = null;
            JObject? childFieldDef = null;

            foreach (var section in formElements.OfType<JObject>())
            {
                var fields = section["fields"] as JArray;
                if (fields == null) continue;

                foreach (var field in fields.OfType<JObject>())
                {
                    if (field["additionalFields"] is not JObject addFields) continue;

                    foreach (var bucket in addFields.Properties())
                    {
                        if (bucket.Value is not JArray children) continue;

                        var match = children.OfType<JObject>()
                            .FirstOrDefault(c => c["name"]?.ToString() == fieldName);
                        if (match != null)
                        {
                            parentFieldName = field["name"]?.ToString();
                            childFieldDef = match;
                            break;
                        }
                    }
                    if (parentFieldName != null) break;
                }
                if (parentFieldName != null) break;
            }

            if (parentFieldName == null || childFieldDef == null) return false;

            foreach (var sectionProp in formDetails.Properties())
            {
                if (sectionProp.Value is not JArray section) continue;

                foreach (var item in section.OfType<JObject>())
                {
                    if (item["name"]?.ToString() != parentFieldName) continue;

                    var newChild = new JObject
                    {
                        ["name"] = fieldName,
                        ["label"] = childFieldDef["label"]?.ToString() ?? fieldName,
                        ["value"] = newValue.DeepClone(),
                    };

                    if (item["additionalFields"] is JArray existing)
                    {
                        if (existing.OfType<JObject>()
                            .Any(c => c["name"]?.ToString() == fieldName))
                            return false;
                        existing.Add(newChild);
                    }
                    else
                    {
                        item["additionalFields"] = new JArray { newChild };
                    }

                    return true;
                }
            }

            return false;
        }

        public async Task<IActionResult> SubmitDocumentChange(IFormCollection form)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    return Unauthorized("Officer details not found.");
                }

                string type = form["type"].ToString();
                if (string.IsNullOrWhiteSpace(type) ||
                    !new[] { "Corrigendum", "Correction", "Amendment" }.Contains(type))
                {
                    return BadRequest("Invalid or missing type. Must be 'Corrigendum', 'Correction', or 'Amendment'.");
                }

                List<string> Files = new List<string>();
                List<string> enclosureFiles = new List<string>();

                if (form.Files != null && form.Files.Count > 0)
                {
                    foreach (var formFile in form.Files)
                    {
                        if (formFile.Length > 0)
                        {
                            string filePath = await helper.GetFilePath(formFile);
                            Files.Add(filePath);
                        }
                    }
                }

                List<string> serverFiles = new List<string>();
                foreach (var key in form.Keys)
                {
                    if (key.StartsWith("serverFiles[") && key.EndsWith("]"))
                    {
                        string fileName = form[key].ToString();
                        if (!string.IsNullOrWhiteSpace(fileName))
                        {
                            serverFiles.Add(fileName);
                        }
                    }
                }

                string referenceNumber = form["referenceNumber"].ToString();
                if (string.IsNullOrWhiteSpace(referenceNumber))
                {
                    return BadRequest("Reference number is required.");
                }

                if (!int.TryParse(form["serviceId"].ToString(), out int serviceId))
                {
                    return BadRequest("Invalid service ID.");
                }

                string remarks = form["remarks"].ToString();
                string corrigendumFieldsJson = form["corrigendumFields"].ToString();
                if (string.IsNullOrWhiteSpace(corrigendumFieldsJson))
                {
                    return BadRequest($"{type} fields are required.");
                }

                string? applicationId = form.ContainsKey("applicationId") &&
                                        !string.IsNullOrWhiteSpace(form["applicationId"])
                    ? form["applicationId"].ToString()
                    : null;

                JObject newCorrigendumFields;
                try
                {
                    newCorrigendumFields = JsonConvert.DeserializeObject<JObject>(corrigendumFieldsJson)!;
                }
                catch (JsonException)
                {
                    return BadRequest($"Invalid {type.ToLower()} fields JSON format.");
                }

                // ==========================================
                // Date sanity check
                // ==========================================
                foreach (var prop in newCorrigendumFields.Properties())
                {
                    if (prop.Name == "Files" || prop.Name == "RemovedFields") continue;

                    var fieldObj = prop.Value as JObject;
                    if (fieldObj == null) continue;

                    var newValue = fieldObj["new_value"]?.ToString();

                    if (!string.IsNullOrEmpty(newValue) && newValue.Contains("-"))
                    {
                        if (DateTime.TryParseExact(newValue, "yyyy-MM-dd",
                                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                        {
                            if (parsedDate.Year < 1900 || parsedDate.Year > DateTime.Now.Year)
                            {
                                return BadRequest(
                                    $"Invalid date '{newValue}' for field '{prop.Name}'. Please check the year.");
                            }
                        }
                    }
                }

                var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == serviceId);
                if (service == null)
                {
                    return BadRequest($"Service with ID {serviceId} not found.");
                }

                var application = dbcontext.CitizenApplications
                    .FirstOrDefault(a => a.Referencenumber == referenceNumber);
                if (application == null)
                {
                    return BadRequest($"Application with reference number '{referenceNumber}' not found.");
                }

                if (type == "Correction")
                {
                    var appWorkflow = JArray.Parse(application.Workflow ?? "[]");
                    if (appWorkflow.Count <= application.Currentplayer ||
                        appWorkflow[application.Currentplayer!]!["designation"]?.ToString() != officer.Role)
                    {
                        return Json(new
                        {
                            status = false,
                            message = "You are not the current officer authorized to perform a Correction."
                        });
                    }
                }

                JObject formDetailsJObject;
                try
                {
                    formDetailsJObject = JObject.Parse(application.Formdetails!)!;
                }
                catch (JsonException ex)
                {
                    return BadRequest(
                        $"Failed to deserialize form details for application with reference number '{referenceNumber}': {ex.Message}");
                }

                if (!formDetailsJObject.TryGetValue("Location", out JToken? locationToken) ||
                    locationToken.Type == JTokenType.Null)
                {
                    return BadRequest(
                        $"'Location' property is missing or null in form details for application with reference number '{referenceNumber}'.");
                }

                string location = locationToken.ToString();

                JArray players;
                try
                {
                    players = JArray.Parse(service.Officereditablefield ?? "[]");
                }
                catch (JsonException ex)
                {
                    return BadRequest($"Failed to parse Officereditablefield: {ex.Message}");
                }

                if (players.Count == 0)
                {
                    return Json(new
                    {
                        status = false,
                        message = "No workflow players defined for this service."
                    });
                }

                // --- Handle enclosure files ---
                foreach (var prop in newCorrigendumFields.Properties())
                {
                    if (prop.Name != "Files")
                    {
                        var field = prop.Value as JObject;
                        if (field != null && field["type"]?.ToString() == "enclosure")
                        {
                            string fileName = field["new_value"]?.ToString()!;
                            if (!string.IsNullOrWhiteSpace(fileName))
                            {
                                var matchingFile = form.Files!
                                    .FirstOrDefault(f => Path.GetFileName(f.FileName) == fileName);
                                if (matchingFile != null && matchingFile.Length > 0)
                                {
                                    string filePath = await helper.GetFilePath(matchingFile);
                                    enclosureFiles.Add(filePath);
                                    field["new_value"] = Path.GetFileName(filePath);
                                }
                                else if (!serverFiles.Contains(fileName))
                                {
                                    return BadRequest(
                                        $"File '{fileName}' for field '{prop.Name}' not found in uploaded files or server files.");
                                }
                            }
                        }
                    }
                }

                // --- Handle per-field supporting documents ---
                var fieldSupportingFileMap = new Dictionary<string, IFormFile>();

                if (form.Files != null)
                {
                    foreach (var file in form.Files)
                    {
                        var contentDisposition =
                            ContentDispositionHeaderValue.Parse(file.ContentDisposition);
                        string fieldName = contentDisposition.Name?.Trim('"') ?? "";

                        if (fieldName.StartsWith("fieldSupportingDocuments[") && fieldName.EndsWith("]"))
                        {
                            string actualFieldName = fieldName.Substring(
                                "fieldSupportingDocuments[".Length,
                                fieldName.Length - "fieldSupportingDocuments[".Length - 1);
                            fieldSupportingFileMap[actualFieldName] = file;
                        }
                    }
                }

                foreach (var prop in newCorrigendumFields.Properties())
                {
                    if (prop.Name == "Files") continue;

                    var fieldObj = prop.Value as JObject;
                    if (fieldObj == null) continue;

                    if (fieldObj.TryGetValue("supporting_document", out JToken? supportingDocToken))
                    {
                        if (fieldSupportingFileMap.TryGetValue(prop.Name, out IFormFile? newFile))
                        {
                            string savedPath = await helper.GetFilePath(newFile);
                            string savedFilename = Path.GetFileName(savedPath);
                            fieldObj["supporting_document"] = savedFilename;
                        }
                    }
                }

                // ============================================================
                // Branch: existing corrigendum vs new corrigendum
                // ============================================================
                if (applicationId != null)
                {
                    var corrigendum = dbcontext.Corrigendum
                        .FirstOrDefault(c => c.Corrigendumid == applicationId && c.Type == type);
                    if (corrigendum == null)
                    {
                        return BadRequest($"{type} with ID {applicationId} not found.");
                    }

                    // ═══════════════════════════════════════════════════════════════
                    // FIX — Replace stored field set with incoming payload
                    //   • field in payload     → stored / overwritten  (edit OR addition)
                    //   • field not in payload → dropped               (deletion)
                    // `Files` carried forward from old record.
                    // ═══════════════════════════════════════════════════════════════
                    var existingFields = JObject.Parse(corrigendum.Corrigendumfields ?? "{}");
                    var corrigendumFields = new JObject();

                    foreach (var prop in newCorrigendumFields.Properties())
                    {
                        if (prop.Name == "Files") continue;
                        corrigendumFields[prop.Name] = prop.Value;
                    }

                    if (existingFields["Files"] is JObject existingFilesBucket)
                    {
                        corrigendumFields["Files"] = existingFilesBucket.DeepClone();
                    }
                    else if (newCorrigendumFields["Files"] is JObject incomingFilesBucket)
                    {
                        corrigendumFields["Files"] = incomingFilesBucket.DeepClone();
                    }
                    else
                    {
                        corrigendumFields["Files"] = new JObject();
                    }

                    if (corrigendumFields["Files"] is not JObject corrigendumFiles)
                    {
                        corrigendumFiles = new JObject();
                        corrigendumFields["Files"] = corrigendumFiles;
                    }
                    // ═══════════════════════════════════════════════════════════════
                    // FIX END
                    // ═══════════════════════════════════════════════════════════════

                    // --- Store files under this officer's role ---
                    var combinedFiles = Files
                        .Select(Path.GetFileName)
                        .Concat(enclosureFiles.Select(Path.GetFileName))
                        .Concat(serverFiles)
                        .Distinct()
                        .ToList();

                    corrigendumFiles[officer.RoleShort!] = new JArray(combinedFiles);

                    corrigendum.Corrigendumfields = corrigendumFields.ToString(Formatting.None);

                    // --- Original workflow handling ---
                    JArray workFlow;
                    try
                    {
                        workFlow = JArray.Parse(corrigendum.Workflow ?? "[]");
                    }
                    catch (JsonException ex)
                    {
                        return BadRequest($"Failed to parse existing workflow: {ex.Message}");
                    }

                    if (workFlow.Count == 0)
                    {
                        return BadRequest("Existing workflow is empty.");
                    }

                    int currentPlayerIndex = corrigendum.Currentplayer;
                    if (currentPlayerIndex < 0 || currentPlayerIndex >= workFlow.Count)
                    {
                        return BadRequest("Invalid current player index.");
                    }

                    workFlow[currentPlayerIndex]["status"] = "forwarded";
                    workFlow[currentPlayerIndex]["canPull"] = "true";
                    workFlow[currentPlayerIndex]["remarks"] = remarks;
                    workFlow[currentPlayerIndex]["completedAt"] = DateTime.Now.ToString(
                        "dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture);

                    if (currentPlayerIndex + 1 < workFlow.Count)
                    {
                        workFlow[currentPlayerIndex + 1]["status"] = "pending";
                        workFlow[currentPlayerIndex + 1]["remarks"] = "";
                        workFlow[currentPlayerIndex + 1]["completedAt"] = "";
                        corrigendum.Currentplayer = currentPlayerIndex + 1;
                    }

                    corrigendum.Workflow = JsonConvert.SerializeObject(workFlow);

                    List<dynamic> history;
                    try
                    {
                        history = JsonConvert.DeserializeObject<List<dynamic>>(corrigendum.History ?? "[]")
                                  ?? new List<dynamic>();
                    }
                    catch (JsonException ex)
                    {
                        return BadRequest($"Failed to parse existing history: {ex.Message}");
                    }

                    var newHistoryEntry = new
                    {
                        actionTaker = officer.Role + " " +
                                      GetOfficerArea(officer.AccessLevel!, formDetailsJObject),
                        status = "forwarded",
                        remarks = remarks,
                        actionTakenOn = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt")
                    };

                    history.Add(newHistoryEntry);
                    corrigendum.History = JsonConvert.SerializeObject(history);
                    corrigendum.Type = type;

                    dbcontext.Corrigendum.Update(corrigendum);
                    await dbcontext.SaveChangesAsync();

                    return Json(new
                    {
                        status = true,
                        message = $"{type} submitted successfully.",
                        corrigendumId = corrigendum.Corrigendumid
                    });
                }
                else
                {
                    // ═══════════════════════════════════════════════════════════════
                    // New corrigendum — ORIGINAL flow restored
                    // ═══════════════════════════════════════════════════════════════
                    var Location = formDetailsJObject["Location"];
                    int Districtid = Convert.ToInt32(
                        Location!.FirstOrDefault(l => l["name"]!.ToString() == "District")!["value"]);

                    var finYear = helper.GetCurrentFinancialYear();
                    var districtDetails = dbcontext.District
                        .FirstOrDefault(s => s.Districtid == Districtid);
                    string districtShort = districtDetails!.Districtshort!;
                    int count = GetCountPerDistrict(Districtid, serviceId);

                    var random = new Random();
                    var rnd = random.Next(100, 1000);

                    string typeCode = type switch
                    {
                        "Corrigendum" => "01",
                        "Correction" => "02",
                        "Amendment" => "03",
                        _ => throw new ArgumentException("Invalid type")
                    };

                    string corrigendumNumber = string.Format(
                        "01{0:D2}{1:D2}{2}{3}{4:D3}{5:D2}",
                        service.Serviceid,
                        districtDetails.Districtid,
                        typeCode,
                        finYear.Split('-')[1],
                        rnd,
                        count);

                    // --- Filtered workflow (9 fields per player) ---
                    var filteredWorkflow = new JArray();
                    foreach (var player in players)
                    {
                        var filteredPlayer = new JObject
                        {
                            ["designation"] = player["designation"],
                            ["accessLevel"] = player["accessLevel"]?.ToString() ?? string.Empty,
                            ["status"] = player["status"],
                            ["completedAt"] = player["completedAt"]?.ToString() ?? string.Empty,
                            ["remarks"] = player["remarks"],
                            ["playerId"] = player["playerId"],
                            ["prevPlayerId"] = player["prevPlayerId"],
                            ["nextPlayerId"] = player["nextPlayerId"],
                            ["canPull"] = player["canPull"]
                        };
                        filteredWorkflow.Add(filteredPlayer);
                    }

                    // --- Find initiating officer's index ---
                    int initiatingPlayerId = -1;
                    for (int i = 0; i < filteredWorkflow.Count; i++)
                    {
                        if (filteredWorkflow[i]["designation"]?.ToString() == officer.Role)
                        {
                            initiatingPlayerId = i;
                            break;
                        }
                    }

                    if (initiatingPlayerId == -1)
                    {
                        return Json(new
                        {
                            status = false,
                            message = "Officer not in workflow. You are not authorized to initiate this."
                        });
                    }

                    // --- Advance: initiator = forwarded, next = pending ---
                    if (filteredWorkflow.Count > 0)
                    {
                        filteredWorkflow[initiatingPlayerId]["status"] = "forwarded";
                        filteredWorkflow[initiatingPlayerId]["remarks"] = remarks;
                        filteredWorkflow[initiatingPlayerId]["completedAt"] =
                            DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt");

                        if (initiatingPlayerId + 1 < filteredWorkflow.Count)
                        {
                            filteredWorkflow[initiatingPlayerId + 1]["status"] = "pending";
                        }
                    }

                    var workFlow = JsonConvert.SerializeObject(filteredWorkflow);

                    var historyEntry = new
                    {
                        officer = officer.Role + " " +
                                  GetOfficerArea(officer.AccessLevel!, formDetailsJObject),
                        status = "Forwarded",
                        remarks = remarks,
                        actionTakenOn = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt")
                    };

                    List<dynamic> History = new List<dynamic> { historyEntry };

                    // --- Build corrigendum fields JSON ---
                    var corrigendumFields = JObject.Parse(corrigendumFieldsJson);
                    corrigendumFields["Files"] = new JObject
                    {
                        [officer.RoleShort!] = new JArray(
                            Files.Select(Path.GetFileName)
                                 .Concat(enclosureFiles.Select(Path.GetFileName))
                                 .Concat(serverFiles)
                                 .Distinct())
                    };

                    var newCorrigendum = new Corrigendum
                    {
                        Corrigendumid = corrigendumNumber,
                        Serviceid = serviceId,
                        Referencenumber = referenceNumber,
                        Location = location,
                        Corrigendumfields = JsonConvert.SerializeObject(corrigendumFields),
                        Workflow = workFlow,
                        Currentplayer = filteredWorkflow.Count > 1 ? 1 : 0,
                        History = JsonConvert.SerializeObject(History),
                        Status = "Initiated",
                        Datatype = "new",
                        Type = type,
                        Createdat = DateTime.Now
                    };

                    dbcontext.Corrigendum.Add(newCorrigendum);
                    await dbcontext.SaveChangesAsync();

                    return Json(new
                    {
                        status = true,
                        message = $"{type} initiated successfully.",
                        corrigendumId = newCorrigendum.Corrigendumid
                    });
                }
            }
            catch (PostgresException ex)
            {
                Console.WriteLine(
                    $"Error in SubmitDocumentChange: {ex.Message}, StackTrace: {ex.StackTrace}");
                return StatusCode(500, new { status = false, message = $"{ex.MessageText}" });
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"Unexpected error in SubmitDocumentChange: {ex.Message}, StackTrace: {ex.StackTrace}");
                return StatusCode(500, new
                {
                    status = false,
                    message = "An unexpected error occurred. Please try again."
                });
            }
        }
        [HttpPost]
        public async Task<IActionResult> HandleCorrigendumAction([FromForm] IFormCollection form)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    return Unauthorized("Officer details not found.");
                }

                string type = form["type"].ToString();
                if (string.IsNullOrWhiteSpace(type) ||
                    !new[] { "Corrigendum", "Correction", "Amendment" }.Contains(type))
                {
                    return BadRequest(
                        "Invalid or missing type. Must be 'Corrigendum', 'Correction', or 'Amendment'.");
                }

                var referenceNumber = form["referenceNumber"].ToString();
                var action = form["action"].ToString();
                var remarks = form["remarks"].ToString();
                var corrigendumId = form["corrigendumId"].ToString();

                List<string> files = new List<string>();
                if (form.Files != null && form.Files.Count > 0)
                {
                    foreach (var formFile in form.Files)
                    {
                        if (formFile.Length > 0)
                        {
                            string filePath = await helper.GetFilePath(formFile);
                            files.Add(filePath);
                        }
                    }
                }

                var corrigendum = dbcontext.Corrigendum
                    .FirstOrDefault(c =>
                        c.Referencenumber == referenceNumber &&
                        c.Corrigendumid == corrigendumId &&
                        c.Type == type);

                if (corrigendum == null)
                {
                    return NotFound($"{type} not found.");
                }

                var citizenApplication = dbcontext.CitizenApplications
                    .FirstOrDefault(c => c.Referencenumber == referenceNumber);

                if (citizenApplication == null)
                {
                    return NotFound("Citizen application not found.");
                }

                var service = dbcontext.Services
                    .FirstOrDefault(s => s.Serviceid == citizenApplication.Serviceid);

                if (service == null)
                {
                    return NotFound("Service not found.");
                }

                if (type == "Correction")
                {
                    var workFlow = JArray.Parse(corrigendum.Workflow ?? "[]");
                    if (workFlow.Count <= corrigendum.Currentplayer ||
                        workFlow[corrigendum.Currentplayer]["designation"]?.ToString() != officer.Role)
                    {
                        return Json(new
                        {
                            status = false,
                            message = "You are not the current officer authorized to handle this Correction."
                        });
                    }
                }

                var formDetails = JObject.Parse(citizenApplication.Formdetails!);
                var corrigendumFields = JObject.Parse(corrigendum.Corrigendumfields ?? "{}");

                int currentPlayer = corrigendum.Currentplayer;
                var workFlowCorrigendum = JArray.Parse(corrigendum.Workflow ?? "[]");

                if (workFlowCorrigendum.Count > 0)
                {
                    if (action == "forward")
                    {
                        workFlowCorrigendum[currentPlayer]["status"] = "forwarded";
                        workFlowCorrigendum[currentPlayer]["canPull"] = true;
                        if (currentPlayer + 1 < workFlowCorrigendum.Count)
                        {
                            workFlowCorrigendum[currentPlayer + 1]["status"] = "pending";
                            corrigendum.Currentplayer = currentPlayer + 1;
                        }
                    }
                    else if (action == "sanction")
                    {
                        workFlowCorrigendum[currentPlayer]["status"] = "sanctioned";
                        corrigendum.Status = "Sanctioned";

                        bool fieldsChanged = ApplyCorrigendumFieldsToFormDetails(
                            formDetails,
                            corrigendumFields,
                            referenceNumber,
                            service.Formelement!);

                        if (fieldsChanged)
                        {
                            citizenApplication.Formdetails = formDetails.ToString(Formatting.None);
                            dbcontext.Entry(citizenApplication)
                                .Property(c => c.Formdetails).IsModified = true;
                        }
                    }
                    else if (action == "return")
                    {
                        workFlowCorrigendum[currentPlayer]["status"] = "returned";
                        workFlowCorrigendum[currentPlayer]["canPull"] = true;
                        if (currentPlayer > 0)
                        {
                            workFlowCorrigendum[currentPlayer - 1]["status"] = "pending";
                            workFlowCorrigendum[currentPlayer - 1]["remarks"] = "";
                            workFlowCorrigendum[currentPlayer - 1]["completedAt"] = "";
                            corrigendum.Currentplayer = currentPlayer - 1;
                        }
                    }
                    else if (action == "verified")
                    {
                        workFlowCorrigendum[currentPlayer]["status"] = "verified";
                        corrigendum.Status = "Verified";

                        bool fieldsChanged = ApplyCorrigendumFieldsToFormDetails(
                            formDetails,
                            corrigendumFields,
                            referenceNumber,
                            service.Formelement!);

                        if (fieldsChanged)
                        {
                            citizenApplication.Formdetails = formDetails.ToString(Formatting.None);
                            dbcontext.Entry(citizenApplication)
                                .Property(c => c.Formdetails).IsModified = true;
                        }
                    }
                    else if (action == "reject")
                    {
                        workFlowCorrigendum[currentPlayer]["status"] = "rejected";
                        corrigendum.Status = "Rejected";
                    }

                    workFlowCorrigendum[currentPlayer]["remarks"] = remarks;
                    workFlowCorrigendum[currentPlayer]["completedAt"] =
                        DateTime.Now.ToString("dd MMMM yyyy hh:mm:ss tt");
                    corrigendum.Workflow = workFlowCorrigendum.ToString(Formatting.None);
                }

                // Update History
                var corrigendumHistory = JsonConvert.DeserializeObject<List<dynamic>>(
                    corrigendum.History ?? "[]") ?? new List<dynamic>();
                var newCorrigendumHistory = new
                {
                    actionTaker = officer.Role + " " + GetOfficerArea(officer.AccessLevel!, formDetails),
                    status = action,
                    remarks = remarks,
                    actionTakenOn = DateTime.Now.ToString("dd MMMM yyyy hh:mm:ss tt"),
                };
                corrigendumHistory.Add(newCorrigendumHistory);
                corrigendum.History = JsonConvert.SerializeObject(corrigendumHistory);

                // Handle Files metadata in corrigendumFields
                if (corrigendumFields["Files"] is not JObject filesObj)
                {
                    filesObj = new JObject();
                    corrigendumFields["Files"] = filesObj;
                }

                // ─────────────────────────────────────────────────────────
                // Special Case: Temporary Disability UDID Card Expiry
                //   1) RemovedFields contains IfTemporaryDisabilityUdid…  ⇒
                //      KindOfDisability changed to PERMANENT ⇒ delete the
                //      expiring eligibility row.
                //   2) Field present with new_value ⇒ update the expiry
                //      (covers date edit AND PERMANENT → TEMPORARY re-add,
                //      which creates a fresh ApplicationExpirations row).
                // ─────────────────────────────────────────────────────────
                bool tempValidUptoRemoved =
                    corrigendumFields["RemovedFields"] is JObject removedFieldsCheck &&
                    removedFieldsCheck.Properties().Any(p =>
                        p.Name == "IfTemporaryDisabilityUdidCardValidUpto");

                if (tempValidUptoRemoved)
                {
                    var expiring = dbcontext.ApplicationExpirations
                        .FirstOrDefault(ae => ae.Referencenumber == referenceNumber);
                    if (expiring != null)
                    {
                        dbcontext.ApplicationExpirations.Remove(expiring);
                        _logger.LogInformation(
                            "Removed ApplicationExpirations for {Ref} — " +
                            "IfTemporaryDisabilityUdidCardValidUpto was removed.",
                            referenceNumber);
                    }
                }
                else if (corrigendumFields["IfTemporaryDisabilityUdidCardValidUpto"] is JObject fieldObj)
                {
                    var newValue = fieldObj["new_value"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(newValue) &&
                        DateOnly.TryParse(newValue, out var parsedDate))
                    {
                        var expiring = dbcontext.ApplicationExpirations
                            .FirstOrDefault(ae => ae.Referencenumber == referenceNumber);

                        if (expiring != null)
                        {
                            expiring.ExpirationDate = parsedDate;
                        }
                        else
                        {
                            dbcontext.ApplicationExpirations.Add(new ApplicationExpirations
                            {
                                Referencenumber = referenceNumber,
                                ExpirationDate = parsedDate,
                            });
                        }
                    }
                }

                var roleKey = officer.RoleShort ?? "Unknown";
                var newFilesArray = new JArray(files.Select(Path.GetFileName));

                if (filesObj[roleKey] is JArray existingFiles)
                {
                    foreach (var file in files)
                    {
                        existingFiles.Add(file);
                    }
                }
                else
                {
                    filesObj[roleKey] = newFilesArray;
                }

                corrigendum.Corrigendumfields = corrigendumFields.ToString(Formatting.None);
                corrigendum.Type = type;

                dbcontext.Corrigendum.Update(corrigendum);

                await dbcontext.SaveChangesAsync();

                try
                {
                    await dbcontext.Database.ExecuteSqlRawAsync(
                        "UPDATE citizen_applications SET is_pcp = is_pcp WHERE referencenumber = {0}",
                        referenceNumber);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to refresh udid_expiry_date for {ReferenceNumber}",
                        referenceNumber);
                }

                if (action == "sanction")
                {
                    bool isUdidGroupCorrigendum =
                        corrigendumFields.ContainsKey("UdidCardNumber") ||
                        corrigendumFields.ContainsKey("UdidCardIssueDate") ||
                        corrigendumFields.ContainsKey("KindOfDisability") ||
                        corrigendumFields.ContainsKey("IfTemporaryDisabilityUdidCardValidUpto");

                    if (!isUdidGroupCorrigendum)
                    {
                        try
                        {
                            await DispatchWebServicesAsync(
                                "CORRIGENDUM_SANCTIONED",
                                null,
                                JArray.Parse(corrigendum.Workflow!),
                                corrigendum,
                                citizenApplication.Serviceid,
                                payload =>
                                {
                                    payload["CorrigendumId"] = corrigendum.Corrigendumid;
                                    var rawFields = payload["CorrigendumFields"];
                                    if (!IsEmptyOrMissing(rawFields))
                                    {
                                        if (rawFields!.Type == JTokenType.String)
                                        {
                                            var cleaned = CleanCorrectionFieldsObject(
                                                rawFields.ToString());
                                            payload["CorrigendumFields"] = cleaned ?? new JObject();
                                        }
                                    }

                                    var sanctionedOn = payload["SanctionedOn"];
                                    if (!IsEmptyOrMissing(sanctionedOn))
                                    {
                                        var s = sanctionedOn!.ToString();
                                        if (Regex.IsMatch(s, @"^\d{4}-\d{2}-\d{2}$"))
                                        {
                                            // already YYYY-MM-DD
                                        }
                                        else if (DateTime.TryParse(s, out var dt))
                                        {
                                            payload["SanctionedOn"] =
                                                dt.ToString("yyyy-MM-dd");
                                        }
                                    }

                                    var regionCode = citizenApplication.Division;
                                    payload["Region"] = regionCode == 1 ? "Jammu"
                                                    : regionCode == 2 ? "Kashmir"
                                                    : "Unknown";

                                    return payload;
                                });
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex,
                                "Error in external service call for Corrigendum {CorrigendumId}: {Message}",
                                corrigendumId, ex.Message);
                        }
                    }
                    else
                    {
                        _logger.LogInformation(
                            "Skipping DispatchWebServicesAsync for UDID group corrigendum {CorrigendumId}",
                            corrigendumId);
                    }
                }

                return Json(new { status = true, message = "Action processed successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception in HandleCorrigendumAction");
                return StatusCode(500, new
                {
                    status = false,
                    response = "An internal error occurred."
                });
            }
        }



        private static bool ApplyCorrigendumFieldsToFormDetails(JObject formDetails, JObject corrigendumFields, string referenceNumber)
        {
            bool fieldsChanged = false;

            foreach (var corrProp in corrigendumFields.Properties())
            {
                // Skip the Files metadata object
                if (corrProp.Name == "Files") continue;

                string fieldName = corrProp.Name;
                string? newValue = corrProp.Value["new_value"]?.ToString();

                if (string.IsNullOrEmpty(newValue)) continue;

                bool found = false;

                // 1. Search for the field in existing formDetails (including inside additionalFields)
                foreach (var section in formDetails.Properties())
                {
                    if (section.Value is JArray sectionArray)
                    {
                        foreach (var item in sectionArray)
                        {
                            if (item is JObject fieldObj)
                            {
                                // Check top-level field
                                if (fieldObj["name"]?.ToString() == fieldName)
                                {
                                    fieldObj["value"] = newValue;
                                    found = true;
                                    fieldsChanged = true;
                                    break;
                                }

                                // Check inside additionalFields (Fixes IfTemporaryDisabilityUdidCardValidUpto)
                                if (fieldObj["additionalFields"] is JArray additionalFields)
                                {
                                    foreach (var addField in additionalFields)
                                    {
                                        if (addField is JObject addFieldObj && addFieldObj["name"]?.ToString() == fieldName)
                                        {
                                            addFieldObj["value"] = newValue;
                                            found = true;
                                            fieldsChanged = true;
                                            break;
                                        }
                                    }
                                }
                            }
                            if (found) break;
                        }
                    }
                    if (found) break;
                }

                // 2. If the field was NOT found, it was missing from the original formDetails.
                // We must add it to the correct nested location (PensionType -> additionalFields)
                // instead of appending it as a top-level field in the section.
                if (!found)
                {
                    var pensionSection = formDetails["Pension Type"] as JArray;
                    if (pensionSection != null)
                    {
                        var pensionTypeField = pensionSection.FirstOrDefault(f => f["name"]?.ToString() == "PensionType") as JObject;

                        if (pensionTypeField != null)
                        {
                            if (pensionTypeField["additionalFields"] == null)
                            {
                                pensionTypeField["additionalFields"] = new JArray();
                            }

                            var addFields = pensionTypeField["additionalFields"] as JArray;

                            // Double-check it's not already there
                            bool alreadyExists = false;
                            foreach (var af in addFields!)
                            {
                                if (af["name"]?.ToString() == fieldName)
                                {
                                    af["value"] = newValue;
                                    alreadyExists = true;
                                    fieldsChanged = true;
                                    break;
                                }
                            }

                            // Inject missing fields (like UdidCardNumber) into the correct nested structure
                            if (!alreadyExists)
                            {
                                var newAddField = new JObject
                                {
                                    ["name"] = fieldName,
                                    ["label"] = corrProp.Value["label"]?.ToString() ?? fieldName,
                                    ["value"] = newValue
                                };
                                addFields.Add(newAddField);
                                fieldsChanged = true;
                            }
                        }
                    }
                    else
                    {
                        // Fallback: If "Pension Type" section doesn't exist for some reason, 
                        // add to the first available section to prevent data loss.
                        var firstSection = formDetails.Properties().FirstOrDefault()?.Value as JArray;
                        if (firstSection != null)
                        {
                            firstSection.Add(new JObject
                            {
                                ["name"] = fieldName,
                                ["label"] = corrProp.Value["label"]?.ToString() ?? fieldName,
                                ["value"] = newValue
                            });
                            fieldsChanged = true;
                        }
                    }
                }
            }

            return fieldsChanged;
        }


        [HttpPost]
        public async Task<IActionResult> UpdateCorrigendumPdf([FromForm] IFormCollection form)
        {
            try
            {
                _logger.LogInformation($"----------------- IS Form NULL : {form == null} IS File Available :{form!.Files.Any()} IS Refernce Number Empty: {string.IsNullOrEmpty(form["referenceNumber"])} IS Corrigendum : {string.IsNullOrEmpty(form["corrigendumId"])} IS Type : {string.IsNullOrEmpty(form["type"])} ---------------------------");
                if (form == null || !form.Files.Any() || string.IsNullOrEmpty(form["referenceNumber"]) || string.IsNullOrEmpty(form["corrigendumId"]) || string.IsNullOrEmpty(form["type"]))
                {
                    _logger.LogInformation("---------------- Missing form data for UpdateCorrigendumPdf. Form: {Form} -----------------------", form);
                    return BadRequest(new { status = false, response = "Missing form data, file, or type." });
                }

                string type = form["type"].ToString();
                if (type != "Corrigendum" && type != "Correction" && type != "Amendment")
                {
                    return BadRequest("Invalid type. Must be 'Corrigendum' or 'Correction' or 'Amendment'.");
                }

                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    _logger.LogWarning("Officer details not found for applicationId: {ApplicationId}, corrigendumId: {Corrigendumid}", form["applicationId"], form["corrigendumId"]);
                    return Unauthorized(new { status = false, response = "Officer details not found." });
                }


                var signedPdf = form.Files["signedPdf"];
                var applicationId = form["referenceNumber"].ToString();
                var corrigendumId = form["corrigendumId"].ToString();

                if (signedPdf == null || signedPdf.Length == 0)
                {
                    _logger.LogWarning("No signed PDF uploaded for applicationId: {ApplicationId}, corrigendumId: {Corrigendumid}", applicationId, corrigendumId);
                    return BadRequest(new { status = false, response = "Signed PDF is required." });
                }

                if (signedPdf.ContentType != "application/pdf")
                {
                    _logger.LogWarning("Invalid file type uploaded for applicationId: {ApplicationId}, corrigendumId: {Corrigendumid}. Expected application/pdf, got {ContentType}", applicationId, corrigendumId, signedPdf.ContentType);
                    return BadRequest(new { status = false, response = "Invalid file type. Only PDF files are allowed." });
                }

                var corrigendum = await dbcontext.Corrigendum
                    .FirstOrDefaultAsync(c => c.Referencenumber == applicationId && c.Corrigendumid == corrigendumId && c.Type == type);
                if (corrigendum == null)
                {
                    _logger.LogWarning("{Type} not found for applicationId: {ApplicationId}, corrigendumId: {Corrigendumid}", type, applicationId, corrigendumId);
                    return NotFound(new { status = false, response = $"{type} not found." });
                }

                if (type == "Correction")
                {
                    var workFlow = JArray.Parse(corrigendum.Workflow ?? "[]");
                    if (workFlow.Count <= corrigendum.Currentplayer || workFlow[corrigendum.Currentplayer]["role"]?.ToString() != officer.Role)
                    {
                        return Json(new { status = false, message = "You are not the current officer authorized to update this Correction PDF." });
                    }
                }

                var fileName = corrigendumId.Replace("/", "_") + $"_{type}SanctionLetter.pdf";
                using var memoryStream = new MemoryStream();
                await signedPdf.CopyToAsync(memoryStream);
                var fileData = memoryStream.ToArray();

                var existingFile = await dbcontext.Userdocuments
                    .FirstOrDefaultAsync(f => f.Filename == fileName);
                if (existingFile != null)
                {
                    existingFile.Filedata = fileData;
                    existingFile.Filetype = "application/pdf";
                    existingFile.Updatedat = DateTime.Now;
                }
                else
                {
                    dbcontext.Userdocuments.Add(new Userdocuments
                    {
                        Filename = fileName,
                        Filedata = fileData,
                        Filetype = "application/pdf",
                        Updatedat = DateTime.Now
                    });
                }

                var workFlowCorrigendum = JArray.Parse(corrigendum.Workflow ?? "[]");
                if (workFlowCorrigendum.Count > 0)
                {
                    workFlowCorrigendum[corrigendum.Currentplayer]["status"] = "sanctioned";
                    workFlowCorrigendum[corrigendum.Currentplayer]["completedAt"] = DateTime.Now.ToString("dd MMMM yyyy hh:mm:ss tt");
                    corrigendum.Workflow = workFlowCorrigendum.ToString(Formatting.None);
                    corrigendum.Status = "Sanctioned";
                }

                dbcontext.Corrigendum.Update(corrigendum);
                await dbcontext.SaveChangesAsync();

                _logger.LogInformation("{Type} PDF updated and status set to sanctioned for applicationId: {ApplicationId}, corrigendumId: {Corrigendumid}", type, applicationId, corrigendumId);

                return Json(new { status = true, path = fileName });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating {Type} PDF for applicationId: {ApplicationId}, corrigendumId: {Corrigendumid}", form["type"], form["applicationId"], form["corrigendumId"]);
                return StatusCode(500, new { status = false, response = $"An error occurred while updating the {form["type"]} PDF: {ex.Message}" });
            }
        }


        [HttpPost]
        public async Task<IActionResult> SendExpirationEmail([FromForm] IFormCollection form)
        {
            try
            {
                string referenceNumber = form["referenceNumber"].ToString();
                string expirationDateString = form["expirationDate"].ToString();

                // If the string is empty, return an error
                if (string.IsNullOrWhiteSpace(expirationDateString))
                {
                    return Json(new { status = false, message = "Expiration date is required." });
                }

                // Parse the date - try multiple common formats
                DateTime parsedExpirationDate;
                string[] expectedFormats = {
                    "dd MMM yyyy",      // 27 Feb 2026
                    "dd/MM/yyyy",        // 27/02/2026
                    "yyyy-MM-dd",         // 2026-02-27
                    "dd-MM-yyyy"          // 27-02-2026
                };

                bool parseSuccess = DateTime.TryParseExact(
                    expirationDateString,
                    expectedFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out parsedExpirationDate
                );

                // If exact parsing fails, try a more flexible approach
                if (!parseSuccess)
                {
                    parseSuccess = DateTime.TryParse(
                        expirationDateString,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out parsedExpirationDate
                    );
                }

                if (!parseSuccess)
                {
                    _logger.LogError($"Failed to parse expiration date: {expirationDateString}");
                    return Json(new { status = false, message = "Invalid date format. Please provide a valid date." });
                }

                var application = dbcontext.CitizenApplications.FirstOrDefault(ca => ca.Referencenumber == referenceNumber);
                if (application == null)
                    return Json(new { status = false, message = "Application not found." });

                var formDetailsJson = JObject.Parse(application.Formdetails!);
                string email = GetFieldValue("Email", formDetailsJson);
                string applicantName = GetFieldValue("ApplicantName", formDetailsJson);

                string htmlMessage = $@"
                <div style='font-family: Arial, sans-serif;'>
                    <h2 style='color: #2e6c80;'>UDID Card Validity Expiring</h2>
                    <p><strong>{applicantName}</strong>,</p>
                    <p>
                        This is a reminder that your UDID Card linked to application reference number 
                        <strong>{referenceNumber}</strong> is expiring on <strong>{parsedExpirationDate:dd MMM yyyy}</strong>.
                    </p>
                    <p>
                        Please renew your UDID card and update your application if a new one has been issued.
                        This is necessary to continue receiving financial assistance under ISSS without interruption.
                    </p>
                    <p>
                        You can log into the portal and update your UDID card details at your earliest convenience.
                    </p>
                    <p>
                        If you've already renewed your UDID card, kindly ignore this message.
                    </p>
                    <br />
                    <p style='font-size: 12px; color: #888;'><br />Your Application Team</p>
                </div>";

                await emailSender.SendEmail(email, "Important: UDID Card Validity Expiring", htmlMessage);

                // Record the manual reminder on the matching expiry record so the daily
                // cron job (which only mails records with mail_sent_count = 0) doesn't repeat it.
                var expiryDate = DateOnly.FromDateTime(parsedExpirationDate);
                var expiryRecord = dbcontext.ApplicationExpirations
                    .FirstOrDefault(ae => ae.Referencenumber == referenceNumber
                                          && ae.IsActive == true
                                          && ae.ExpirationDate == expiryDate);
                if (expiryRecord != null)
                {
                    expiryRecord.MailSentCount += 1;
                    expiryRecord.LastNotifiedAt = DateTime.UtcNow;
                    await dbcontext.SaveChangesAsync();
                }
                else
                {
                    _logger.LogWarning(
                        "SendExpirationEmail: no active expiry record for {Ref} on {Date}; email sent but not recorded.",
                        referenceNumber, expiryDate);
                }

                return Json(new { status = true, message = "Email Sent Successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in SendExpirationEmail");
                return Json(new { status = false, message = "An error occurred while sending the email." });
            }
        }


        private string? FindDuplicatePaymentConflict(string referenceNumber)
        {
            var ca = dbcontext.CitizenApplications
                .AsNoTracking()
                .FirstOrDefault(x => x.Referencenumber == referenceNumber);

            if (ca?.Formdetails == null) return null;

            string accountNumber;
            try
            {
                var fd = JToken.Parse(ca.Formdetails);
                accountNumber = (GetFieldValue("AccountNumber", fd) ?? "").Trim();
            }
            catch { return null; }

            if (string.IsNullOrWhiteSpace(accountNumber)) return null;

            var matchingRefs = dbcontext.Database
                .SqlQueryRaw<string>(
                    @"SELECT ca.referencenumber AS ""Value""
              FROM public.citizen_applications ca
              WHERE ca.referencenumber <> {0}
                AND ca.status = 'Sanctioned'
                AND ca.formdetails_flat->>'AccountNumber' = {1}",
                    referenceNumber, accountNumber)
                .ToList();

            if (matchingRefs.Count == 0) return null;

            var activelyWithheldRefs = dbcontext.WithheldApplications
                .AsNoTracking()
                .Where(wa => matchingRefs.Contains(wa.Referencenumber)
                          && wa.Iswithheld == true
                          && wa.Status != null
                          && wa.Status.ToLower() == "approved")
                .Select(wa => wa.Referencenumber)
                .ToList()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return matchingRefs
                .Where(r => !activelyWithheldRefs.Contains(r))
                .FirstOrDefault();
        }
        // Helper Function End

        [HttpPost]
        public async Task<IActionResult> CreateWithheldApplication([FromForm] IFormCollection form)
        {
            if (form == null)
                return BadRequest(new { status = false, message = "Request body is not multipart/form-data." });

            if (!ModelState.IsValid)
                _logger.LogWarning("CreateWithheldApplication ModelState: {Errors}",
                    string.Join(" | ", ModelState
                        .Where(kv => kv.Value?.Errors.Count > 0)
                        .Select(kv => $"{kv.Key}: {string.Join(",", kv.Value!.Errors.Select(e => e.ErrorMessage))}")));

            try
            {
                var officer = GetOfficerDetails();

                if (officer == null)
                    return Json(new { status = false, message = "Unauthorized." });

                string referenceNumber = form["Referencenumber"].ToString();
                if (string.IsNullOrEmpty(referenceNumber))
                    return BadRequest(new { status = false, message = "Referencenumber is required." });

                if (!int.TryParse(form["Serviceid"], out int serviceId) || serviceId <= 0)
                    return BadRequest(new { status = false, message = "Valid Serviceid is required." });

                string withheldType = form["WithheldType"].ToString();
                string withheldReason = form["WithheldReason"].ToString();
                string action = form["Action"].ToString();

                bool isWithheld = true;
                if (form.ContainsKey("IsWithheld"))
                {
                    var rawIsWithheld = form["IsWithheld"].ToString();
                    if (bool.TryParse(rawIsWithheld, out var parsed))
                        isWithheld = parsed;
                }

                if (isWithheld == false)
                {
                    var conflictRef = FindDuplicatePaymentConflict(referenceNumber);
                    if (conflictRef != null)
                    {
                        return Json(new
                        {
                            status = false,
                            message =
                                $"Cannot create a released withhold record. Another sanctioned application " +
                                $"({conflictRef}) on the same bank account is not withheld."
                        });
                    }
                }

                if (string.IsNullOrEmpty(withheldType) || string.IsNullOrEmpty(withheldReason) || string.IsNullOrEmpty(action))
                    return BadRequest(new { status = false, message = "All required fields must be filled." });

                var existingRecords = dbcontext.WithheldApplications
                    .Where(wa => wa.Referencenumber == referenceNumber && wa.Serviceid == serviceId)
                    .ToList();

                var activeRecord = existingRecords.FirstOrDefault(IsWithheldRecordActive);
                if (activeRecord != null)
                    return BadRequest(new
                    {
                        status = false,
                        message = "An active withheld record already exists for this application. Update it instead of creating a new one."
                    });

                var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == serviceId);
                if (service == null)
                    return BadRequest(new { status = false, message = "Service not found." });

                var citizenApp = dbcontext.CitizenApplications
                    .FirstOrDefault(ca => ca.Referencenumber == referenceNumber);
                if (citizenApp == null)
                    return BadRequest(new { status = false, message = "Citizen application not found." });

                List<dynamic> workflow;
                try
                {
                    workflow = JsonConvert.DeserializeObject<List<dynamic>>(service.Officereditablefield ?? "[]")!;
                }
                catch
                {
                    return BadRequest(new { status = false, message = "Invalid workflow configuration." });
                }

                dynamic currentOfficer = workflow.FirstOrDefault(p => p.designation == officer.Role)!;
                if (currentOfficer == null)
                    return BadRequest(new { status = false, message = "Officer not in workflow." });

                int currentPlayerId = (int)currentOfficer.playerId;
                bool isLastPlayer = currentPlayerId == workflow.Count - 1;

                bool canWithhold = (bool?)currentOfficer.canWithhold ?? false;
                bool canDirectWithheld = (bool?)currentOfficer.canDirectWithheld ?? false;

                if (!canWithhold && !canDirectWithheld)
                    return BadRequest(new { status = false, message = "You don't have authority to withhold." });

                if (action == "forward")
                {
                    if (isLastPlayer)
                        return BadRequest(new { status = false, message = "Last player cannot forward, must approve." });
                    if (!canWithhold)
                        return BadRequest(new { status = false, message = "You don't have 'canWithhold' authority to forward." });
                }
                else if (action == "approve")
                {
                    if (!canDirectWithheld && !isLastPlayer)
                        return BadRequest(new { status = false, message = "You don't have authority to directly approve." });
                }
                else
                {
                    return BadRequest(new { status = false, message = "Invalid action." });
                }

                var fileNames = new List<string>();
                var files = form.Files.GetFiles("Files");
                foreach (var file in files)
                {
                    if (file.Length > 0)
                    {
                        var fileName = await helper.GetFilePath(file);
                        if (!string.IsNullOrEmpty(fileName) && fileName != "No file provided.")
                            fileNames.Add(fileName);
                    }
                }

                JObject formDetailsJObject;
                try
                {
                    formDetailsJObject = JObject.Parse(citizenApp.Formdetails!);
                }
                catch
                {
                    return BadRequest(new { status = false, message = "Invalid form details." });
                }

                string location = formDetailsJObject["Location"]?.ToString() ?? "";

                var filteredWorkflow = new JArray();
                foreach (var player in workflow)
                {
                    filteredWorkflow.Add(new JObject
                    {
                        ["designation"] = player["designation"],
                        ["playerId"] = player["playerId"],
                        ["status"] = player["status"]?.ToString() ?? "",
                        ["completedAt"] = player["completedAt"]?.ToString() ?? "",
                        ["remarks"] = player["remarks"]?.ToString() ?? "",
                        ["canPull"] = false
                    });
                }

                int newCurrentPlayer = 0;

                if (filteredWorkflow.Count > 0)
                {
                    if (action == "approve")
                    {
                        filteredWorkflow[currentPlayerId]["status"] = "approved";
                        filteredWorkflow[currentPlayerId]["remarks"] = withheldReason;
                        filteredWorkflow[currentPlayerId]["completedAt"] = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt");
                        newCurrentPlayer = currentPlayerId;
                    }
                    else if (action == "forward")
                    {
                        filteredWorkflow[currentPlayerId]["status"] = "forwarded";
                        filteredWorkflow[currentPlayerId]["canPull"] = true;
                        filteredWorkflow[currentPlayerId]["remarks"] = withheldReason;
                        filteredWorkflow[currentPlayerId]["completedAt"] = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt");

                        if (currentPlayerId + 1 < filteredWorkflow.Count)
                        {
                            filteredWorkflow[currentPlayerId + 1]["status"] = "pending";
                            newCurrentPlayer = currentPlayerId + 1;
                        }
                    }
                }

                var history = new
                {
                    officer = officer.Role + " " + GetOfficerArea(officer.AccessLevel!, formDetailsJObject),
                    status = action == "approve" ? "approved" : "forwarded",
                    remarks = withheldReason,
                    actionTakenOn = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt"),
                    playerId = currentPlayerId
                };

                List<dynamic> HistoryList = new List<dynamic> { history };

                var newApplication = new WithheldApplications
                {
                    Serviceid = serviceId,
                    Referencenumber = referenceNumber,
                    Location = location,
                    Workflow = JsonConvert.SerializeObject(filteredWorkflow),
                    Currentplayer = newCurrentPlayer,
                    History = JsonConvert.SerializeObject(HistoryList),
                    Iswithheld = isWithheld,
                    Withheldtype = withheldType,
                    Withheldreason = withheldReason,
                    Status = action == "approve" ? "Approved" : "Initiated",
                    Datatype = "new",
                    Files = fileNames.Count > 0 ? JsonConvert.SerializeObject(fileNames) : null,
                };

                _logger.LogWarning(
                    "WITHHELD CREATE DEBUG — form has IsWithheld key: {HasKey}, raw value: '{Raw}', parsed isWithheld: {Final}, action: '{Action}'",
                    form.ContainsKey("IsWithheld"),
                    form.ContainsKey("IsWithheld") ? form["IsWithheld"].ToString() : "<missing>",
                    isWithheld,
                    action);

                dbcontext.WithheldApplications.Add(newApplication);
                await dbcontext.SaveChangesAsync();

                if (action == "approve")
                {
                    var citizenDivision = citizenApp.Division;

                    await DispatchWebServicesAsync(
                        "WITHHELD_APPROVED",
                        null,
                        JArray.Parse(newApplication.Workflow!),
                        newApplication,
                        serviceId,
                        payload =>
                        {
                            payload["WithheldId"] = newApplication.WithheldId;
                            payload["Region"] = citizenDivision == 1 ? "Jammu"
                                              : citizenDivision == 2 ? "Kashmir"
                                              : "Unknown";

                            var rawIsWithheld = payload["IsWithhel"];
                            if (rawIsWithheld != null && rawIsWithheld.Type == JTokenType.Boolean)
                                payload["IsWithhel"] = rawIsWithheld.Value<bool>() ? "YES" : "NO";

                            payload["Remarks"] = withheldReason ?? "";

                            var approvedOn = payload["ApprovedOn"];
                            if (!IsEmptyOrMissing(approvedOn))
                            {
                                var s = approvedOn!.ToString();
                                if (!System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{4}-\d{2}-\d{2}$"))
                                {
                                    if (DateOnly.TryParse(s, out var d) && d != DateOnly.MinValue)
                                        payload["ApprovedOn"] = d.ToString("yyyy-MM-dd");
                                    else if (DateTime.TryParse(s, out var dt) && dt.Year > 1900)
                                        payload["ApprovedOn"] = dt.ToString("yyyy-MM-dd");
                                }
                            }
                            else
                            {
                                payload["ApprovedOn"] = DateTime.UtcNow.ToString("yyyy-MM-dd");
                            }

                            return payload;
                        });
                }

                return Ok(new
                {
                    status = true,
                    message = "Withheld application created successfully.",
                    files = fileNames
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { status = false, message = "Failed to create application: " + ex.Message });
            }
        }        // Helper function Start

        [HttpPost]
        public async Task<IActionResult> UpdateWithheldApplication([FromForm] IFormCollection form)
        {
            try
            {
                var officer = GetOfficerDetails();

                if (officer == null)
                    return Json(new { status = false, message = "Unauthorized." });

                string referenceNumber = form["ReferenceNumber"].ToString();
                if (string.IsNullOrEmpty(referenceNumber))
                    return BadRequest(new { status = false, message = "Referencenumber is required." });

                if (!int.TryParse(form["Serviceid"], out int serviceId) || serviceId <= 0)
                    return BadRequest(new { status = false, message = "Valid Serviceid is required." });

                // ★ MOVED UP: parse action early so the duplicate-payment guard can be skipped
                // for reject (reject is not a payment decision — it just closes the workflow).
                string action = form["Action"].ToString();
                string withheldType = form["WithheldType"].ToString();
                string withheldReason = form["WithheldReason"].ToString();

                if (!bool.TryParse(form["IsWithheld"], out bool isWithheld))
                    return BadRequest(new { status = false, message = "Invalid IsWithheld value." });

                // ★ UPDATED: run duplicate-payment guard only for non-reject actions.
                // Reject closes the workflow without changing withhold state, so blocking it
                // would only strand the user on an already-released record.
                if (isWithheld == false && action != "reject")
                {
                    var conflictRef = FindDuplicatePaymentConflict(referenceNumber);
                    if (conflictRef != null)
                    {
                        return Json(new
                        {
                            status = false,
                            message =
                                $"Cannot release this application. Another sanctioned application " +
                                $"({conflictRef}) on the same bank account is not withheld. " +
                                $"Releasing this one would cause a duplicate payment."
                        });
                    }
                }

                var application = dbcontext.WithheldApplications
                    .Where(wa => wa.Referencenumber == referenceNumber && wa.Serviceid == serviceId)
                    .ToList()
                    .FirstOrDefault(IsWithheldRecordActive);

                if (application == null)
                    return NotFound(new { status = false, message = "No active withheld application to update." });

                var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == serviceId);
                if (service == null)
                    return BadRequest(new { status = false, message = "Service not found." });

                var citizenApp = dbcontext.CitizenApplications
                    .FirstOrDefault(ca => ca.Referencenumber == referenceNumber);
                if (citizenApp == null)
                    return BadRequest(new { status = false, message = "Citizen application not found." });

                List<dynamic> workflow;
                try
                {
                    workflow = JsonConvert.DeserializeObject<List<dynamic>>(service.Officereditablefield ?? "[]")!;
                }
                catch
                {
                    return BadRequest(new { status = false, message = "Invalid workflow configuration." });
                }

                dynamic currentOfficer = workflow.FirstOrDefault(p => p.designation == officer.Role)!;
                if (currentOfficer == null)
                    return BadRequest(new { status = false, message = "Officer not in workflow." });

                int currentPlayerId = (int)currentOfficer.playerId;
                bool isLastPlayer = currentPlayerId == workflow.Count - 1;

                int nextPlayerId = currentPlayerId + 1;
                int previousPlayerId = currentPlayerId - 1;

                bool canWithhold = (bool?)currentOfficer.canWithhold ?? false;
                bool canDirectWithheld = (bool?)currentOfficer.canDirectWithheld ?? false;

                bool isWithholdingOfficer = false;
                var historyList = JsonConvert.DeserializeObject<List<dynamic>>(application.History ?? "[]");
                var withheldEntry = historyList?.LastOrDefault(h =>
                    h.status == "withheld" || h.status == "approved");
                if (withheldEntry != null && withheldEntry!.ContainsKey("playerId"))
                {
                    int withheldPlayerId = (int)withheldEntry!.playerId;
                    isWithholdingOfficer = currentPlayerId == withheldPlayerId;
                }

                if (application.Currentplayer != currentPlayerId)
                    return BadRequest(new { status = false, message = "You are not the current player for this application." });

                // Lock "false → true" to the creating officer only. Once a cycle has been
                // submitted as "not withheld" (isWithheld = false), downstream officers cannot
                // re-enable the withhold. They can Approve (keeping it false), Return it, or Reject it.
                var firstHistoryEntry = historyList?.FirstOrDefault();
                bool isCreator = firstHistoryEntry != null &&
                    firstHistoryEntry!.ContainsKey("playerId") &&
                    (int)firstHistoryEntry!.playerId == currentPlayerId;

                if (!application.Iswithheld && isWithheld && !isCreator && action != "reject")
                {
                    return BadRequest(new
                    {
                        status = false,
                        message = "This application was submitted as 'not withheld'. Only the initiating officer can change that decision."
                    });
                }

                if (action == "approve")
                {
                    if (!isWithheld)
                    {
                        if (!isWithholdingOfficer && !isLastPlayer && !canDirectWithheld)
                            return BadRequest(new { status = false, message = "Only the officer who withheld, last player, or direct authority can approve release." });
                    }
                    else
                    {
                        if (!canDirectWithheld && !isLastPlayer)
                            return BadRequest(new { status = false, message = "You don't have authority to approve withheld." });
                    }
                }
                else if (action == "forward")
                {
                    if (isLastPlayer)
                        return BadRequest(new { status = false, message = "Last player cannot forward, must approve." });

                    if (!canWithhold)
                        return BadRequest(new { status = false, message = "You don't have 'canWithhold' authority to forward." });
                }
                else if (action == "return")
                {
                    if (currentPlayerId <= 0)
                        return BadRequest(new { status = false, message = "Cannot return further — already at first player." });
                }
                else if (action == "reject")
                {
                    // ★ NEW: Reject is a terminal action available to the current player.
                    // Defense-in-depth: don't allow reject on an actively-withheld + approved
                    // record — the only legal action in that state is to release it.
                    if (application.Iswithheld &&
                        string.Equals(application.Status, "Approved", StringComparison.OrdinalIgnoreCase))
                    {
                        return BadRequest(new
                        {
                            status = false,
                            message = "Cannot reject an approved withheld application. Only release is allowed."
                        });
                    }
                }
                else
                {
                    return BadRequest(new { status = false, message = "Invalid action." });
                }

                var existingFiles = new List<string>();
                if (!string.IsNullOrEmpty(application.Files))
                    existingFiles = JsonConvert.DeserializeObject<List<string>>(application.Files) ?? new List<string>();

                var existingFilesFromForm = form["ExistingFiles"];
                if (!StringValues.IsNullOrEmpty(existingFilesFromForm))
                {
                    var filesToKeep = existingFilesFromForm.ToString()
                        .Split(',', StringSplitOptions.RemoveEmptyEntries);
                    existingFiles = existingFiles.Where(f => filesToKeep.Contains(f)).ToList();
                }

                var newFiles = form.Files.GetFiles("Files");
                foreach (var file in newFiles)
                {
                    if (file.Length > 0)
                    {
                        var fileName = await helper.GetFilePath(file);
                        if (!string.IsNullOrEmpty(fileName) && fileName != "No file provided.")
                            existingFiles.Add(fileName);
                    }
                }

                JObject formDetailsJObject;
                try
                {
                    formDetailsJObject = JObject.Parse(citizenApp.Formdetails!);
                }
                catch
                {
                    return BadRequest(new { status = false, message = "Invalid form details." });
                }

                List<dynamic> workflowStatus;
                try
                {
                    workflowStatus = JsonConvert.DeserializeObject<List<dynamic>>(application.Workflow ?? "[]")!;
                    if (workflowStatus == null || workflowStatus.Count == 0)
                        throw new JsonException("empty");
                }
                catch
                {
                    workflowStatus = new List<dynamic>();
                    for (int i = 0; i < workflow.Count; i++)
                    {
                        workflowStatus.Add(new JObject
                        {
                            ["designation"] = workflow[i].designation?.ToString() ?? "",
                            ["playerId"] = workflow[i].playerId,
                            ["status"] = "",
                            ["completedAt"] = "",
                            ["remarks"] = "",
                            ["canPull"] = false
                        });
                    }
                    if (workflowStatus.Count > currentPlayerId)
                    {
                        workflowStatus[currentPlayerId]["status"] = "pending";
                    }
                }

                if (workflowStatus.Count > currentPlayerId)
                {
                    var acting = workflowStatus[currentPlayerId] as JObject;

                    if (action == "forward")
                    {
                        acting!["status"] = "forwarded";
                        acting["canPull"] = true;
                        if (currentPlayerId + 1 < workflowStatus.Count)
                        {
                            var next = workflowStatus[currentPlayerId + 1] as JObject;
                            next!["status"] = "pending";
                            next["remarks"] = "";
                            next["completedAt"] = "";
                            application.Currentplayer = currentPlayerId + 1;
                        }
                    }
                    else if (action == "approve")
                    {
                        acting!["status"] = "approved";
                        application.Status = "Approved";
                    }
                    else if (action == "return")
                    {
                        acting!["status"] = "returned";
                        acting["canPull"] = true;
                        if (currentPlayerId > 0)
                        {
                            var prev = workflowStatus[currentPlayerId - 1] as JObject;
                            prev!["status"] = "pending";
                            prev["remarks"] = "";
                            prev["completedAt"] = "";
                            application.Currentplayer = currentPlayerId - 1;
                        }
                    }
                    else if (action == "reject")
                    {
                        acting!["status"] = "rejected";
                        acting["canPull"] = false;
                        application.Status = "Rejected";
                    }

                    acting!["remarks"] = withheldReason;
                    acting["completedAt"] = DateTime.Now.ToString("dd MMMM yyyy hh:mm:ss tt");
                    application.Workflow = JsonConvert.SerializeObject(workflowStatus);
                }

                List<dynamic> history;
                try
                {
                    history = JsonConvert.DeserializeObject<List<dynamic>>(application.History ?? "[]")!;
                }
                catch
                {
                    history = new List<dynamic>();
                }

                string historyStatus;
                if (action == "forward")
                {
                    historyStatus = "forwarded";
                    if (!isWithheld && application.Iswithheld)
                        withheldReason = $"Request to release: {withheldReason}";
                }
                else if (action == "return")
                {
                    historyStatus = "returned";
                }
                else if (action == "reject")
                {
                    historyStatus = "rejected";
                }
                else if (action == "approve")
                {
                    historyStatus = isWithheld ? "withheld" : "released";
                }
                else
                {
                    historyStatus = action;
                }

                history.Add(new
                {
                    officer = officer.Role + " " + GetOfficerArea(officer.AccessLevel!, formDetailsJObject),
                    status = historyStatus,
                    remarks = withheldReason,
                    actionTakenOn = DateTime.Now.ToString("dd MMMM yyyy hh:mm:ss tt"),
                    playerId = currentPlayerId
                });

                int newCurrentPlayer = currentPlayerId;
                if (action == "forward") newCurrentPlayer = nextPlayerId;
                else if (action == "return") newCurrentPlayer = previousPlayerId;
                // ★ reject: keep currentPlayerId (terminal — no further player)

                application.Withheldtype = withheldType;
                application.Withheldreason = withheldReason;
                application.Iswithheld = isWithheld;
                application.Currentplayer = newCurrentPlayer;
                application.History = JsonConvert.SerializeObject(history);
                application.Workflow = JsonConvert.SerializeObject(workflowStatus);

                // ★ FIXED: previously this line was
                //     application.Status = action == "approve" ? "Approved" : "Initiated";
                // which silently overwrote the "Rejected" status set above. Now reject is preserved.
                application.Status = action == "approve" ? "Approved"
                                   : action == "reject" ? "Rejected"
                                   : "Initiated";

                application.Files = existingFiles.Count > 0 ? JsonConvert.SerializeObject(existingFiles) : null;

                if (isWithheld && action == "approve")
                    application.Withheldon = DateOnly.FromDateTime(DateTime.Now);
                else if (!isWithheld && action == "approve")
                    application.Withheldon = null;

                await dbcontext.SaveChangesAsync();

                // Only approve dispatches the WITHHELD_APPROVED webhook. Reject/Return/Forward
                // do not — they don't finalize the withhold.
                if (action == "approve")
                {
                    var citizenDivision = citizenApp.Division;
                    var finalWithheldReason = withheldReason;
                    var finalIsWithheld = isWithheld;
                    var finalWithheldOn = application.Withheldon;

                    await DispatchWebServicesAsync(
                        "WITHHELD_APPROVED",
                        null,
                        JArray.Parse(application.Workflow!),
                        application,
                        serviceId,
                        payload =>
                        {
                            payload["WithheldId"] = application.WithheldId;
                            payload["Region"] = citizenDivision == 1 ? "Jammu"
                                              : citizenDivision == 2 ? "Kashmir"
                                              : "Unknown";

                            payload["IsWithhel"] = finalIsWithheld ? "YES" : "NO";
                            payload["Remarks"] = finalWithheldReason ?? "";

                            if (finalWithheldOn.HasValue && finalWithheldOn.Value != DateOnly.MinValue)
                                payload["ApprovedOn"] = finalWithheldOn.Value.ToString("yyyy-MM-dd");
                            else if (finalIsWithheld)
                                payload["ApprovedOn"] = DateTime.UtcNow.ToString("yyyy-MM-dd");
                            else
                                payload.Remove("ApprovedOn");

                            return payload;
                        });
                }

                // ★ Return / Reject specific success message so the frontend toast is accurate
                // even if the frontend's own fallback isn't reached.
                string successMessage = action == "reject"
                    ? "Withheld application rejected successfully."
                    : action == "return"
                        ? "Withheld application returned to the previous officer."
                        : "Withheld application updated successfully.";

                return Ok(new
                {
                    status = true,
                    message = successMessage,
                    files = existingFiles
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { status = false, message = "Failed to update application: " + ex.Message });
            }
        }


        [HttpPost]
        public async Task<IActionResult> UpdateAadhaarToken([FromForm] IFormCollection form)
        {
            if (form == null)
                return BadRequest(new { success = false, message = "Form data is required." });

            var referenceNumber = form["referenceNumber"].ToString().Trim();
            var aadhaarToken = form["aadhaarToken"].ToString().Trim();

            if (string.IsNullOrWhiteSpace(referenceNumber))
                return BadRequest(new { success = false, message = "Referencenumber is required." });

            if (string.IsNullOrWhiteSpace(aadhaarToken))
                return BadRequest(new { success = false, message = "AadhaarToken is required." });

            try
            {
                // Call PostgreSQL function using FromSqlRaw
                await dbcontext.Database.ExecuteSqlRawAsync(
                    "SELECT update_aadhaar_token_by_reference({0}, {1})",
                    referenceNumber, aadhaarToken);

                return Ok(new { success = true, message = "Aadhaar token updated successfully." });
            }
            catch (PostgresException pgEx)
            {
                _logger.LogError(pgEx, "PostgreSQL error updating Aadhaar token for {Ref}", referenceNumber);
                return StatusCode(500, new { success = false, message = "Database error." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating Aadhaar token for {Ref}", referenceNumber);
                return StatusCode(500, new { success = false, message = "Server error." });
            }
        }

        [HttpPost]
        public async Task<IActionResult> PrepareEsign([FromForm] IFormFile pdfBlob, [FromForm] string userName, [FromForm] string signPosition, [FromForm] int pageNo, [FromForm] string applicationId)
        {
            var tempDir = Path.Combine(_webHostEnvironment.WebRootPath, "Temp");
            Directory.CreateDirectory(tempDir);

            var preparedPdfPath = Path.Combine(tempDir, $"prepared_pdf_{applicationId}_{Guid.NewGuid():N}.pdf");
            try
            {
                _logger.LogInformation("Starting eSign for applicationId: {ApplicationId}, user: {UserName}", applicationId, userName);

                if (pdfBlob == null || pdfBlob.Length == 0)
                    return BadRequest(new { status = false, message = "No PDF uploaded." });
                if (pageNo < 1)
                    return BadRequest(new { status = false, message = "Invalid page number." });
                if (string.IsNullOrEmpty(userName))
                    return BadRequest(new { status = false, message = "Username is required." });
                if (!new[] { "1", "2" }.Contains(signPosition))
                    return BadRequest(new { status = false, message = "Invalid sign position." });

                await using var inputStream = pdfBlob.OpenReadStream();
                var memoryStream = new MemoryStream();
                await inputStream.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                var clientCertPath = Path.Combine(_webHostEnvironment.WebRootPath, _config["Certificate:CertPath"] ?? throw new InvalidOperationException("Certificate:CertPath not configured"));
                var clientCertPassword = _config["Certificate:CertPassword"] ?? throw new InvalidOperationException("Certificate:CertPassword not configured");

                var callbackUrl = $"{Request.Scheme}://{Request.Host}/Officer/EsignResponse";
                var gatewayResponseUrl = $"https://esigngw.jk.gov.in/eSign21/response?rs={Uri.EscapeDataString(callbackUrl)}";

                var txnId = $"999-EDJK-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid():N}".Substring(0, 30);
                _logger.LogInformation("Generated txnId: {TxnId}", txnId);

                var sb = new StringBuilder();
                byte[] preparedPdf = null!;
                var xmlSettings = new XmlWriterSettings
                {
                    Indent = false,
                    NewLineHandling = NewLineHandling.None,
                    OmitXmlDeclaration = false
                };

                using (var writer = XmlWriter.Create(sb, xmlSettings))
                {
                    writer.WriteProcessingInstruction("xml", @"version=""1.0"" encoding=""UTF-8""");
                    writer.WriteStartElement("Esign");
                    writer.WriteAttributeString("AuthMode", "1");
                    writer.WriteAttributeString("ver", "2.1");
                    writer.WriteAttributeString("sc", "Y");
                    writer.WriteAttributeString("ts", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("txn", txnId);
                    writer.WriteAttributeString("ekycId", "");
                    writer.WriteAttributeString("aspId", "JKIT-900");
                    writer.WriteAttributeString("ekycIdType", "A");
                    writer.WriteAttributeString("responseSigType", "pkcs7");
                    writer.WriteAttributeString("responseUrl", gatewayResponseUrl);

                    writer.WriteStartElement("Docs");
                    writer.WriteStartElement("InputHash");
                    writer.WriteAttributeString("id", "1");
                    writer.WriteAttributeString("hashAlgorithm", "SHA256");
                    writer.WriteAttributeString("docInfo", "Sanction Letter");

                    var (documentHash, pdfBytes) = await GetDocumentHashAsync(memoryStream, userName, signPosition, pageNo);
                    preparedPdf = pdfBytes;
                    writer.WriteString(documentHash);

                    writer.WriteEndElement();
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                    writer.Flush();
                }

                var strxml = sb.ToString().Trim();
                if (string.IsNullOrEmpty(strxml))
                    throw new InvalidOperationException("Generated XML is empty");

                _logger.LogDebug("Generated XML preview: {Xml}", strxml.Substring(0, Math.Min(strxml.Length, 500)));

                if (!System.IO.File.Exists(clientCertPath))
                    throw new FileNotFoundException("Client certificate not found", clientCertPath);

                var clientCert = X509CertificateLoader.LoadPkcs12FromFile(clientCertPath, clientCertPassword, X509KeyStorageFlags.EphemeralKeySet);
                if (clientCert.NotAfter < DateTime.Now)
                    throw new InvalidOperationException("Client certificate has expired");

                _logger.LogInformation("Certificate loaded: Subject={Subject}, Thumbprint={Thumbprint}, ValidFrom={ValidFrom}, ValidTo={ValidTo}",
                    clientCert.Subject, clientCert.Thumbprint, clientCert.NotBefore, clientCert.NotAfter);

                var signedXml = SignXml(strxml);
                _logger.LogDebug("Signed XML preview: {SignedXml}", signedXml.Substring(0, Math.Min(signedXml.Length, 500)));

                var xmlFilePath = Path.Combine(_webHostEnvironment.WebRootPath, "Uploads", $"xml_{applicationId}_{txnId}.xml");
                _logger.LogInformation("Saving XML to path: {Path}", xmlFilePath);
                await System.IO.File.WriteAllTextAsync(xmlFilePath, signedXml);

                await System.IO.File.WriteAllBytesAsync(preparedPdfPath, preparedPdf);
                if (!System.IO.File.Exists(preparedPdfPath))
                    throw new IOException($"Failed to save temporary PDF at {preparedPdfPath}");

                _logger.LogInformation("Saved temporary PDF at {Path}", preparedPdfPath);

                var cacheEntry = new
                {
                    PreparedPdfPath = preparedPdfPath,
                    ApplicationId = applicationId,
                    TxnId = txnId
                };
                var cacheKey = $"esign_{txnId}";
                _memoryCache.Set(cacheKey, cacheEntry, TimeSpan.FromHours(1));
                _logger.LogInformation("Cached eSign data with key: {CacheKey}", cacheKey);

                return Ok(new
                {
                    status = true,
                    signedXml = System.IO.File.ReadAllText(xmlFilePath),
                    clientrequestURL = callbackUrl,
                    username = userName,
                    userId = "2",
                    txnId = txnId
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in PrepareEsign: {Message}", ex.Message);
                if (System.IO.File.Exists(preparedPdfPath))
                {
                    try { System.IO.File.Delete(preparedPdfPath); } catch { }
                }
                return StatusCode(500, new { status = false, message = ex.Message });
            }
        }

        [HttpGet]
        public IActionResult CheckESignStatus([FromQuery] string applicationId)
        {
            try
            {
                var signedPdfPath = Path.Combine(_webHostEnvironment.WebRootPath, "Temp", $"signed_pdf_{applicationId}.pdf");
                var isSigned = System.IO.File.Exists(signedPdfPath);
                _logger.LogInformation("Checking eSign status for applicationId: {ApplicationId}, Signed PDF exists: {IsSigned}", applicationId, isSigned);
                var fileName = applicationId.Replace("/", "_") + "_SanctionLetter.pdf";
                return Ok(new { success = isSigned, path = isSigned ? fileName : null });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in CheckESignStatus: {Message}", ex.Message);
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [AllowAnonymous]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> EsignResponse(IFormCollection form)
        {
            string? preparedPath = null;
            try
            {
                _logger.LogInformation("Processing EsignResponse action");
                _logger.LogInformation("Response headers: {Headers}", string.Join(", ", Request.Headers.Select(h => $"{h.Key}: {h.Value}")));
                _logger.LogInformation("Response form data: {FormData}", string.Join(", ", form.Select(f => $"{f.Key}: {f.Value.ToString().Substring(0, Math.Min(f.Value.ToString().Length, 100))}")));

                var resp = form["respon"];
                if (string.IsNullOrEmpty(resp))
                {
                    _logger.LogWarning("No response XML received");
                    return Json(new { success = false, message = "No response received from eSign service." });
                }

                var xmlDoc = new XmlDocument();
                xmlDoc.LoadXml(resp!);
                var txnId = xmlDoc.SelectSingleNode("/EsignResp/@txn")?.Value;
                if (string.IsNullOrEmpty(txnId))
                {
                    _logger.LogWarning("No transaction ID in response XML");
                    return Json(new { success = false, message = "Invalid response: No transaction ID." });
                }
                _logger.LogInformation("Received txnId: {TxnId}", txnId);

                var cacheKey = $"esign_{txnId}";
                if (!_memoryCache.TryGetValue(cacheKey, out dynamic? cacheEntry))
                {
                    _logger.LogWarning("No cache entry found for key: {CacheKey}", cacheKey);
                    return Json(new { success = false, message = "Invalid session data or temporary PDF not found. Cache key missing." });
                }

                preparedPath = cacheEntry!.PreparedPdfPath as string;
                var applicationId = cacheEntry.ApplicationId as string;
                var cachedTxnId = cacheEntry.TxnId as string;

                if (string.IsNullOrEmpty(applicationId) || string.IsNullOrEmpty(preparedPath))
                {
                    _logger.LogWarning("Invalid cache data: ApplicationId={ApplicationId}, PreparedPdfPath={PreparedPdfPath}", applicationId, preparedPath);
                    return Json(new { success = false, message = "Invalid cache data." });
                }

                if (cachedTxnId != txnId)
                {
                    _logger.LogWarning("Transaction ID mismatch: Cached={CachedTxnId}, Received={ReceivedTxnId}", cachedTxnId, txnId);
                    return Json(new { success = false, message = "Transaction ID mismatch." });
                }

                if (!System.IO.File.Exists(preparedPath))
                {
                    _logger.LogWarning("Temporary PDF not found at {PreparedPath}", preparedPath);
                    return Json(new { success = false, message = "Temporary PDF not found." });
                }

                if (!CheckESignUserName(resp!))
                {
                    _logger.LogWarning("Invalid user certificate");
                    return Json(new { success = false, message = "Invalid user certificate." });
                }

                var signedPdfPath = Path.Combine(_webHostEnvironment.WebRootPath, "Temp", $"signed_pdf_{applicationId}.pdf");

                byte[] pdfBytes;
                await using (var fileStream = new FileStream(preparedPath, FileMode.Open, FileAccess.Read))
                using (var ms = new MemoryStream())
                {
                    await fileStream.CopyToAsync(ms);
                    pdfBytes = ms.ToArray();
                }


                using (var memoryStream = new MemoryStream())
                {
                    await memoryStream.WriteAsync(pdfBytes, 0, pdfBytes.Length);
                    memoryStream.Position = 0;

                    _logger.LogDebug("Embedding signature into PDF for applicationId: {ApplicationId}", applicationId);
                    EmbedSignature(resp!, memoryStream);
                    await memoryStream.FlushAsync();

                    await System.IO.File.WriteAllBytesAsync(signedPdfPath, memoryStream.ToArray());
                }

                try
                {
                    System.IO.File.Delete(preparedPath);
                    _logger.LogInformation("Deleted temporary PDF at {PreparedPath}", preparedPath);
                }
                catch (IOException ex)
                {
                    _logger.LogWarning("Failed to delete temporary PDF at {PreparedPath}: {Message}", preparedPath, ex.Message);
                }

                var node = xmlDoc.SelectSingleNode("/EsignResp");
                var esign_status = node?.Attributes?["status"]?.Value ?? "";
                var interrorCode = node?.Attributes?["errCode"]?.Value ?? "";
                var strmsg = node?.Attributes?["errMsg"]?.Value ?? "";
                if (esign_status != "1")
                {
                    _logger.LogWarning("eSign failed: {ErrorMsg} ({ErrorCode})", strmsg, interrorCode);
                    return Json(new { success = false, message = $"eSign failed: {strmsg} ({interrorCode})" });
                }

                var xmlFilePathPattern = Path.Combine(_webHostEnvironment.WebRootPath, "Uploads", $"xml_{applicationId}_*.xml");
                foreach (var file in System.IO.Directory.GetFiles(Path.GetDirectoryName(xmlFilePathPattern) ?? "", Path.GetFileName(xmlFilePathPattern)))
                {
                    _logger.LogInformation("Cleaning up XML file at {Path}", file);
                    try
                    {
                        System.IO.File.Delete(file);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogWarning("Failed to delete XML file at {Path}: {Message}", file, ex.Message);
                    }
                }

                byte[] signedBytes;
                await using (var fs = new FileStream(signedPdfPath, FileMode.Open, FileAccess.Read))
                using (var ms = new MemoryStream())
                {
                    await fs.CopyToAsync(ms);
                    signedBytes = ms.ToArray();
                }


                var fileName = applicationId.Replace("/", "_") + "_SanctionLetter.pdf";
                var existingFile = await dbcontext.Userdocuments.FirstOrDefaultAsync(f => f.Filename == fileName);
                if (existingFile != null)
                {
                    existingFile.Filedata = signedBytes;
                    existingFile.Updatedat = DateTime.Now;
                }
                else
                {
                    dbcontext.Userdocuments.Add(new Userdocuments
                    {
                        Filename = fileName,
                        Filedata = signedBytes,
                        Filetype = "application/pdf",
                        Updatedat = DateTime.Now
                    });
                }
                await dbcontext.SaveChangesAsync();

                _memoryCache.Remove(cacheKey);
                _logger.LogInformation("Removed cache entry for key: {CacheKey}", cacheKey);

                _logger.LogInformation("eSign completed successfully for applicationId: {ApplicationId}", applicationId);
                return Json(new { success = true, message = "PDF signed successfully.", path = fileName });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in EsignResponse: {Message}", ex.Message);
                if (!string.IsNullOrEmpty(preparedPath) && System.IO.File.Exists(preparedPath))
                {
                    try { System.IO.File.Delete(preparedPath); } catch { }
                }
                return Json(new { success = false, message = $"Error processing response: {ex.Message}" });
            }
        }
    }
}
