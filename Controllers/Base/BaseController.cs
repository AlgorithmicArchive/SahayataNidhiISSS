using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;
using Wangkanai.Detection.Services;
using System.Diagnostics;
using SahayataNidhi.Services;
using System.Text.Json;          // Fixes the 'Stopwatch' error

namespace SahayataNidhi.Controllers
{
    public partial class BaseController(SwdjkContext dbcontext, ILogger<BaseController> logger, IDetectionService detection, IWebHostEnvironment webHostEnvironment, IConfiguration config, UserHelperFunctions helper, SessionRepository sessionRepo, IReferenceDataService referenceData) : Controller
    {
        protected readonly SwdjkContext dbcontext = dbcontext;
        protected readonly ILogger<BaseController> _logger = logger;
        private readonly IDetectionService _detection = detection;
        private readonly IWebHostEnvironment _webHostEnvironment = webHostEnvironment;
        private readonly IConfiguration _config = config;
        protected readonly UserHelperFunctions helper = helper;
        private readonly SessionRepository _sessionRepo = sessionRepo;
        protected readonly IReferenceDataService _referenceData = referenceData;
        private const long MinImageFile = 20 * 1024;  // 20KB
        private const long MaxImageFile = 50 * 1024;  // 50KB
        private const long MinPdfFile = 100 * 1024; // 100KB
        private const long MaxPdfFile = 600 * 1024; // 600KB

        [HttpPost]
        public async Task<IActionResult> SaveTableSettings([FromForm] IFormCollection form)
        {
            string storageKey = form["storageKey"].ToString(); // ✅ fixed typo
            string storageValue = form["storageValue"].ToString();

            var userId = Convert.ToInt32(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);
            // OPTIMIZATION: async + AsNoTracking is not possible here since we update the entity,
            // but tracking is only needed on this single fetched row (was sync before).
            var userDetails = await dbcontext.Users.FirstOrDefaultAsync(u => u.Userid == userId);

            if (userDetails == null || string.IsNullOrWhiteSpace(userDetails.Additionaldetails))
            {
                return BadRequest("User not found or AdditionalDetails is empty.");
            }

            // Parse AdditionalDetails as JSON
            var additionalDetails = JObject.Parse(userDetails.Additionaldetails);

            if (additionalDetails.TryGetValue("TableSettings", out JToken? tableSettingsToken) &&
                tableSettingsToken is JObject tableSettings)
            {
                // Update or add the key
                tableSettings[storageKey] = JsonConvert.DeserializeObject<dynamic>(storageValue);
            }
            else
            {
                // Create new TableSettings section
                additionalDetails["TableSettings"] = new JObject
                {
                    [storageKey] = storageValue
                };
            }

            // ✅ Important: Save updated JSON back to user object
            userDetails.Additionaldetails = additionalDetails.ToString();

            // Persist changes
            await dbcontext.SaveChangesAsync();

            return Json(new { status = true });
        }



        // ─────────────────────────────────────────────────────────────────────
        // SHARED HELPERS
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>Parse headers JSON into KVP list (from WebService config = UNMASKED).</summary>
        private static List<KeyValuePair<string, string>> ParseHeaders(string headersJson)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrWhiteSpace(headersJson)) return list;
            try
            {
                var arr = JArray.Parse(headersJson);
                foreach (var item in arr.OfType<JObject>())
                {
                    var key = item["key"]?.ToString();
                    var value = item["value"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(key))
                        list.Add(new KeyValuePair<string, string>(key, value ?? ""));
                }
            }
            catch { /* ignore malformed */ }
            return list;
        }

        /// <summary>
        /// Parses a downstream web-service response body and reports business-level success.
        /// Handles both flat payloads and region-wrapped payloads (e.g. { "KASHMIR": { ... } }).
        /// Success requires StatusCode == 200 AND success == true — same rule as before,
        /// but evaluated after unwrapping the region envelope.
        /// </summary>
        private static (bool success, int? statusCode, string? error)
            ParseWebServiceResponse(string? responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
                return (false, null, "Empty response body");

            try
            {
                var root = JObject.Parse(responseBody);

                // ── Unwrap region envelope: { "KASHMIR": { success, StatusCode, ... } } ──
                JToken payload = root;
                if (!root.ContainsKey("success") && !root.ContainsKey("StatusCode"))
                {
                    var firstObjectProp = root.Properties()
                        .FirstOrDefault(p => p.Value.Type == JTokenType.Object);
                    if (firstObjectProp != null)
                        payload = firstObjectProp.Value;
                }

                bool? success = payload["success"]?.Type == JTokenType.Boolean
                    ? payload["success"]!.Value<bool>()
                    : null;

                int? statusCode = payload["StatusCode"]?.Type == JTokenType.Integer
                    ? payload["StatusCode"]!.Value<int>()
                    : null;

                string? message = payload["Message"]?.Type == JTokenType.String
                    ? payload["Message"]!.Value<string>()
                    : null;

                // ── Business rule (unchanged semantics, now applied post-unwrap) ──
                bool isSuccess = statusCode == 200 && success == true;

                string? error = isSuccess
                    ? null
                    : (message
                       ?? (statusCode.HasValue
                             ? $"Downstream reported StatusCode={statusCode}, success={success}"
                             : "No success/StatusCode indicators in response"));

                return (isSuccess, statusCode, error);
            }
            catch (Newtonsoft.Json.JsonException ex)
            {
                return (false, null, $"Invalid JSON response: {ex.Message}");
            }
        }
        private static async Task<WebserviceLogs> SendAndBuildLogAsync(
     HttpClient client,
     WebserviceLogs sourceLog,
     Webservice webService,
     List<KeyValuePair<string, string>> headers)
        {
            var newLog = new WebserviceLogs
            {
                Executionid = Guid.NewGuid(),
                Webserviceid = webService.Id,
                Serviceid = webService.Serviceid,
                Triggername = sourceLog.Triggername,
                Referencenumber = sourceLog.Referencenumber,
                Attemptnumber = sourceLog.Attemptnumber + 1,   // was hard-coded to 1
                Requesturl = sourceLog.Requesturl,
                Requestmethod = "POST",
                Requestheaders = sourceLog.Requestheaders,
                Requestbody = sourceLog.Requestbody,
                Issuccess = false,
                Createdat = DateTime.UtcNow
            };

            var sw = Stopwatch.StartNew();

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, sourceLog.Requesturl);

                foreach (var h in headers)
                {
                    if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                        continue;
                    request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                }

                request.Content = new StringContent(
                    sourceLog.Requestbody ?? "", Encoding.UTF8, "application/json");

                using var response = await client.SendAsync(request);
                sw.Stop();

                var body = await response.Content.ReadAsStringAsync();

                newLog.Responsestatuscode = (int)response.StatusCode;
                newLog.Responsebody = body.Length > 20000 ? body.Substring(0, 20000) : body;
                newLog.Durationms = sw.ElapsedMilliseconds;

                // ── Business-level success check (handles region-wrapped payloads) ──
                var (success, parsedStatus, parseError) = ParseWebServiceResponse(body);
                newLog.Issuccess = success;
                if (!success)
                    newLog.Errormessage = parseError;
            }
            catch (Exception ex)
            {
                sw.Stop();
                newLog.Errormessage = ex.Message;
                newLog.Durationms = sw.ElapsedMilliseconds;
                newLog.Issuccess = false;
            }

            return newLog;
        }        
        
        // ─────────────────────────────────────────────────────────────────────
        // SINGLE RESEND (refactored — same behaviour, uses helpers)
        // ─────────────────────────────────────────────────────────────────────

        [HttpPost]
        public async Task<IActionResult> ResendWebServiceRequest([FromForm] int logId)
        {
            var log = await dbcontext.WebserviceLogs.FirstOrDefaultAsync(x => x.Id == logId);
            if (log == null)
                return NotFound(new { status = false, message = "Log not found" });

            if (!await OfficerCanResendWebServiceAsync(log.Webserviceid))
                return StatusCode(403, new { status = false, message = "You do not have permission to resend this web service." });

            // ✅ Acquire (not just check) — prevents two concurrent single resends
            if (!WebServiceResendLock.TryAcquire(log.Webserviceid))
                return Conflict(new { status = false, message = "A resend is already in progress for this web service. Please wait until it finishes." });

            try
            {
                var webService = await dbcontext.Webservice.FirstOrDefaultAsync(w => w.Id == log.Webserviceid);
                if (webService == null)
                    return NotFound(new { status = false, message = "Web service configuration not found" });

                var headers = ParseHeaders(webService.Headers!);
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                var newLog = await SendAndBuildLogAsync(client, log, webService, headers);

                dbcontext.WebserviceLogs.Add(newLog);
                await dbcontext.SaveChangesAsync();

                return Ok(new
                {
                    status = newLog.Issuccess,
                    message = newLog.Issuccess ? "Request resent successfully!" : "Request failed again. Check logs.",
                    data = newLog
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error resending web service request");
                return StatusCode(500, new { status = false, message = ex.Message });
            }
            finally
            {
                WebServiceResendLock.Release(log.Webserviceid);
            }
        }
        // ─────────────────────────────────────────────────────────────────────
        // BATCH RESEND — all failed for a web service
        // ─────────────────────────────────────────────────────────────────────

        [HttpPost]
        public async Task<IActionResult> ResendAllFailedWebServiceRequests(
     [FromForm] int webserviceId,
     [FromForm] int maxCount = 100,
     [FromForm] bool deduplicateByExecution = true)
        {
            // ── NEW: permission check ─────────────────────────────────────────
            if (!await OfficerCanResendWebServiceAsync(webserviceId))
                return StatusCode(403, new { status = false, message = "You do not have permission to resend this web service." });

            // ── NEW: acquire system-wide lock ────────────────────────────────
            if (!WebServiceResendLock.TryAcquire(webserviceId))
                return Conflict(new { status = false, message = "A resend is already in progress for this web service. Please wait until it finishes." });

            try
            {
                if (maxCount <= 0 || maxCount > 500) maxCount = 100;

                var webService = await dbcontext.Webservice.FirstOrDefaultAsync(w => w.Id == webserviceId);
                if (webService == null)
                    return NotFound(new { status = false, message = "Web service configuration not found" });

                // ── Select candidates (unchanged) ────────────────────────────
                List<WebserviceLogs> candidates;
                if (deduplicateByExecution)
                {
                    var latestIds = await dbcontext.WebserviceLogs
                        .AsNoTracking()
                        .Where(x => x.Webserviceid == webserviceId && !x.Issuccess)
                        .GroupBy(x => x.Executionid)
                        .Select(g => g
                            .OrderByDescending(x => x.Attemptnumber)
                            .ThenByDescending(x => x.Createdat)
                            .Select(x => x.Id)
                            .First())
                        .Take(maxCount)
                        .ToListAsync();

                    candidates = await dbcontext.WebserviceLogs
                        .AsNoTracking()
                        .Where(x => latestIds.Contains(x.Id))
                        .ToListAsync();
                }
                else
                {
                    candidates = await dbcontext.WebserviceLogs
                        .AsNoTracking()
                        .Where(x => x.Webserviceid == webserviceId && !x.Issuccess)
                        .OrderByDescending(x => x.Createdat)
                        .Take(maxCount)
                        .ToListAsync();
                }

                if (candidates.Count == 0)
                {
                    return Ok(new
                    {
                        status = true,
                        message = "No failed requests to resend.",
                        summary = new { total = 0, succeeded = 0, failed = 0 },
                        results = Array.Empty<object>()
                    });
                }

                // ── Send (unchanged) ─────────────────────────────────────────
                var headers = ParseHeaders(webService.Headers!);
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

                var newLogs = new List<WebserviceLogs>(candidates.Count);
                var gate = new SemaphoreSlim(5);
                var lockObj = new object();

                var tasks = candidates.Select(async src =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var built = await SendAndBuildLogAsync(client, src, webService, headers);
                        lock (lockObj) newLogs.Add(built);
                    }
                    finally { gate.Release(); }
                });

                await Task.WhenAll(tasks);

                dbcontext.WebserviceLogs.AddRange(newLogs);
                await dbcontext.SaveChangesAsync();

                var succeeded = newLogs.Count(x => x.Issuccess);
                var failed = newLogs.Count - succeeded;

                return Ok(new
                {
                    status = failed == 0,
                    message = $"Resent {newLogs.Count} request(s). {succeeded} succeeded, {failed} failed.",
                    summary = new { total = newLogs.Count, succeeded, failed },
                    results = newLogs.Select(x => new
                    {
                        id = x.Id,
                        executionId = x.Executionid,
                        referenceNumber = x.Referencenumber,
                        success = x.Issuccess,
                        statusCode = x.Responsestatuscode,
                        errorMessage = x.Errormessage,
                        durationMs = x.Durationms
                    })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during bulk resend of web service requests");
                return StatusCode(500, new { status = false, message = ex.Message });
            }
            finally
            {
                // ── NEW: always release the lock ──────────────────────────────
                WebServiceResendLock.Release(webserviceId);
            }
        }

    }
}