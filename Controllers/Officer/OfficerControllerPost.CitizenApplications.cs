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
