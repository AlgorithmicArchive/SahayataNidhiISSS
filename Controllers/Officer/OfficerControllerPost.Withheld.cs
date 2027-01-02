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
    public partial class OfficerController
    {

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

                    // Approve / reject are final: nobody in the chain may pull it back afterwards
                    if (action == "approve" || action == "reject")
                    {
                        foreach (var node in workflowStatus.OfType<JObject>())
                            node["canPull"] = false;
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
    }
}
