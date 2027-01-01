using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;
using SahayataNidhi.Models.Test;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>
    /// Test sandbox: citizen-side submission. Reads/writes ONLY citizen_applications_test
    /// (see Migration_TestApplications.sql). No SMS / email / payment / web-service side effects,
    /// and the real reference-number counters are not touched.
    /// </summary>
    [Authorize(Roles = "Citizen,Kios Operator")]
    [TestSandbox]
    [Route("Sandbox/[action]")]
    public class TestCitizenController(SwdjkContext db, UserHelperFunctions helper, IConfiguration config) : Controller
    {
        // Sandbox tables (citizen_applications_test, actionhistory_test); `db` is used read-only for shared reference data.
        private readonly TestDbContext tdb = new(config);

        protected override void Dispose(bool disposing)
        {
            if (disposing) tdb.Dispose();
            base.Dispose(disposing);
        }

        private int UserId => Convert.ToInt32(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);

        [HttpGet]
        public async Task<IActionResult> GetServices()
        {
            var services = await db.Services.AsNoTracking()
                .Where(s => s.Active == false && s.Activeforofficers == false)
                .OrderBy(s => s.Serviceid)
                .Select(s => new { serviceId = s.Serviceid, serviceName = s.Servicename })
                .ToListAsync();
            return Json(new { status = true, services });
        }

        /// <summary>
        /// Full-form submission for the sandbox. Takes the exact payload the real form posts to
        /// /User/InsertFormDetails (flat formDetails + uploaded files), builds the same nested
        /// document and workflow, but stores it in citizen_applications_test. Skipped on purpose:
        /// eligibility/duplicate validation, Aadhaar OTP, payments, notifications, real counters.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> SubmitForm([FromForm] IFormCollection form)
        {
            int userId = UserId;
            if (!int.TryParse(form["serviceId"].ToString(), out int serviceId))
                return Json(new { status = false, message = "Invalid or missing ServiceId." });

            string status = form["status"].ToString();
            string referenceNumber = form["referenceNumber"].ToString();
            bool isDraft = status == "Incomplete";
            string dbStatus = isDraft ? "Incomplete" : "Initiated";

            var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Serviceid == serviceId);
            if (service == null) return Json(new { status = false, message = "Service not found." });

            JObject raw;
            try { raw = JObject.Parse(form["formDetails"].ToString()); }
            catch { return Json(new { status = false, message = "Invalid form details." }); }

            var fileMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in form.Files)
                fileMap[file.Name] = await helper.GetFilePath(file, null, null, "document");

            var formConfig = JArray.Parse(service.Formelement ?? "[]");
            JObject formDetails = TestFormBuilder.BuildNestedFromFlat(raw, formConfig, fileMap);

            int? districtId = int.TryParse(FormJsonHelper.FindFieldRecursively(formDetails, "District")?["value"]?.ToString(), out int d) ? d : null;
            if (districtId == null)
                return Json(new { status = false, message = "District is required." });
            var district = await db.District.AsNoTracking().FirstOrDefaultAsync(x => x.Districtid == districtId);
            if (district == null) return Json(new { status = false, message = "District not found." });

            int division = district.Division;
            string? tehsilStr = FormJsonHelper.FindFieldRecursively(formDetails, "Tehsil")?["value"]?.ToString();
            if (int.TryParse(tehsilStr, out int tehsilId))
            {
                var tehsil = await db.Tswotehsil.AsNoTracking().FirstOrDefaultAsync(t => t.Tehsilid == tehsilId);
                if (tehsil?.Districtid != null && tehsil.Districtid != districtId)
                {
                    var td = await db.District.AsNoTracking().FirstOrDefaultAsync(x => x.Districtid == tehsil.Districtid);
                    division = td?.Division ?? division;
                }
            }

            string now = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture);
            CitizenApplicationsTest app;
            if (string.IsNullOrEmpty(referenceNumber))
            {
                if (string.IsNullOrWhiteSpace(service.Officereditablefield))
                    return Json(new { status = false, message = "Service has no workflow." });
                var players = JArray.Parse(service.Officereditablefield);
                if (players.Count == 0) return Json(new { status = false, message = "Service workflow is empty." });

                var workflow = new JArray(players.Select(p => new JObject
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
                }));
                workflow[0]["status"] = "pending";

                string stamp = DateTime.Now.ToString("yyMMddHHmmssfff", CultureInfo.InvariantCulture);
                app = new CitizenApplicationsTest
                {
                    Referencenumber = "TEST" + stamp + Random.Shared.Next(10, 100),
                    Referencenumberalphanumeric = $"TEST-{service.Nameshort}-{district.Districtshort}/{stamp}",
                    CitizenId = userId,
                    Serviceid = serviceId,
                    Workflow = workflow.ToString(Newtonsoft.Json.Formatting.None),
                    Currentplayer = 0,
                    Datatype = "new"
                };
                TestHistory.Add(tdb, app.Referencenumber, "Citizen", isDraft ? "Saved as draft" : "Submitted", null, null, null);
                tdb.CitizenApplicationsTest.Add(app);
            }
            else
            {
                app = await tdb.CitizenApplicationsTest
                    .FirstOrDefaultAsync(a => a.Referencenumber == referenceNumber && a.CitizenId == userId)
                    ?? null!;
                if (app == null) return Json(new { status = false, message = "Application not found." });
                if (app.Status != "Incomplete")
                    return Json(new { status = false, message = "Only drafts can be edited." });
                TestHistory.Add(tdb, app.Referencenumber, "Citizen", isDraft ? "Saved as draft" : "Submitted", null, null, null);
            }

            app.Formdetails = formDetails.ToString(Newtonsoft.Json.Formatting.None);
            app.Status = dbStatus;
            app.Division = division;
            app.CreatedAt = now;
            await tdb.SaveChangesAsync();

            return Json(new
            {
                status = true,
                type = isDraft ? "Save" : "Submit",
                referenceNumber = app.Referencenumber
            });
        }

        [HttpGet]
        public async Task<IActionResult> MyApplications()
        {
            int uid = UserId;
            var rows = await tdb.CitizenApplicationsTest.AsNoTracking()
                .Where(a => a.CitizenId == uid)
                .OrderByDescending(a => a.Referencenumber)
                .ToListAsync();

            var serviceNames = await db.Services.AsNoTracking()
                .Where(s => rows.Select(r => r.Serviceid).Contains(s.Serviceid))
                .ToDictionaryAsync(s => s.Serviceid, s => s.Servicename);

            var list = rows.Select(a =>
            {
                var wf = SafeArray(a.Workflow);
                int cp = a.Currentplayer ?? 0;
                var cur = cp >= 0 && cp < wf.Count ? wf[cp] : null;
                string curStatus = cur?["status"]?.ToString() ?? "";
                return new
                {
                    referenceNumber = a.Referencenumber,
                    serviceName = serviceNames.GetValueOrDefault(a.Serviceid),
                    status = a.Status,
                    createdAt = a.CreatedAt,
                    currentlyWith = curStatus == "returntoedit" ? "Citizen" : cur?["designation"]?.ToString(),
                    currentStepStatus = curStatus,
                    canResubmit = curStatus == "returntoedit",
                    remarks = cur?["remarks"]?.ToString(),
                    history = wf.Where(s => !string.IsNullOrEmpty(s["status"]?.ToString()))
                        .Select(s => new
                        {
                            designation = s["designation"]?.ToString(),
                            status = s["status"]?.ToString(),
                            completedAt = s["completedAt"]?.ToString(),
                            remarks = s["remarks"]?.ToString()
                        })
                };
            });
            return Json(new { status = true, applications = list });
        }

        public class ResubmitRequest { public string? ReferenceNumber { get; set; } }

        /// <summary>Citizen sends back an application that an officer returned for correction.</summary>
        [HttpPost]
        public async Task<IActionResult> Resubmit([FromBody] ResubmitRequest req)
        {
            int uid = UserId;
            var app = await tdb.CitizenApplicationsTest
                .FirstOrDefaultAsync(a => a.Referencenumber == req.ReferenceNumber && a.CitizenId == uid);
            if (app == null) return Json(new { status = false, message = "Application not found." });

            var wf = SafeArray(app.Workflow);
            int cp = app.Currentplayer ?? 0;
            if (cp < 0 || cp >= wf.Count || wf[cp]["status"]?.ToString() != "returntoedit")
                return Json(new { status = false, message = "This application was not returned for correction." });

            wf[cp]["status"] = "pending";
            wf[cp]["completedAt"] = "";
            app.Workflow = wf.ToString(Newtonsoft.Json.Formatting.None);
            TestHistory.Add(tdb, app.Referencenumber, "Citizen", "Resubmitted", null, null, null);
            await tdb.SaveChangesAsync();
            return Json(new { status = true, message = "Application re-submitted." });
        }

        /// <summary>Wipe this citizen's test applications.</summary>
        [HttpPost]
        public async Task<IActionResult> DeleteMine()
        {
            int uid = UserId;
            var refs = await tdb.CitizenApplicationsTest.Where(a => a.CitizenId == uid).Select(a => a.Referencenumber).ToListAsync();
            await tdb.ActionhistoryTest.Where(h => refs.Contains(h.Referencenumber)).ExecuteDeleteAsync();
            int n = await tdb.CitizenApplicationsTest.Where(a => a.CitizenId == uid).ExecuteDeleteAsync();
            return Json(new { status = true, deleted = n });
        }

        private static JArray SafeArray(string? json)
        {
            try { return string.IsNullOrWhiteSpace(json) ? new JArray() : JArray.Parse(json); }
            catch { return new JArray(); }
        }
    }
}
