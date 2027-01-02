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
    }
}
