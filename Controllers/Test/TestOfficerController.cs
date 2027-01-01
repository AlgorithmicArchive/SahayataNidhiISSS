using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Npgsql;
using SahayataNidhi.Models.Entities;
using SahayataNidhi.Models.Test;
using SahayataNidhi.Services;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>
    /// Test sandbox: officer-side processing of applications in citizen_applications_test.
    /// Lists/counts come from get_applications_for_officer_test / get_dashboard_counts_test.
    /// Actions mirror OfficerController.HandleAction (Forward / ReturnToPlayer / ReturnToCitizen /
    /// Sanction / Reject) without pools, snapshots, notifications or web services.
    /// </summary>
    [Authorize(Roles = "Officer")]
    [TestSandbox]
    [Route("Sandbox/[action]")]
    public class TestOfficerController(SwdjkContext db, IReferenceDataService referenceData, IConfiguration config) : Controller
    {
        // Sandbox tables (citizen_applications_test, actionhistory_test); `db` is used read-only for shared reference data.
        private readonly TestDbContext tdb = new(config);

        protected override void Dispose(bool disposing)
        {
            if (disposing) tdb.Dispose();
            base.Dispose(disposing);
        }

        private static readonly string[] Actions = ["Forward", "ReturnToPlayer", "ReturnToCitizen", "Sanction", "Reject"];

        private OfficerDetailsModal? GetOfficer()
        {
            if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int uid)) return null;
            return db.Database
                .SqlQueryRaw<OfficerDetailsModal>("SELECT * FROM get_officer_details({0})", uid)
                .AsEnumerable()
                .FirstOrDefault();
        }

        [HttpGet]
        public IActionResult GetContext()
        {
            var officer = GetOfficer();
            if (officer == null) return Json(new { status = false, message = "Officer not found." });

            var services = db.Database
                .SqlQueryRaw<OfficerServiceListModal>("SELECT * FROM get_services_by_role({0})", officer.Role ?? "")
                .AsEnumerable().ToList();

            return Json(new
            {
                status = true,
                role = officer.Role,
                accessLevel = officer.AccessLevel,
                accessCode = officer.AccessCode,
                services
            });
        }

        [HttpGet]
        public IActionResult GetCounts(int serviceId)
        {
            var officer = GetOfficer();
            if (officer == null) return Json(new { status = false, message = "Officer not found." });

            var counts = tdb.Database.SqlQueryRaw<DashboardCounts>(
                "SELECT * FROM get_dashboard_counts_test(@accesslevel, @accesscode, @serviceid, @takenby, @divisioncode, @datatype)",
                new NpgsqlParameter("@accesslevel", officer.AccessLevel ?? (object)DBNull.Value),
                new NpgsqlParameter("@accesscode", officer.AccessCode ?? (object)DBNull.Value),
                new NpgsqlParameter("@serviceid", serviceId),
                new NpgsqlParameter("@takenby", officer.Role ?? (object)DBNull.Value),
                new NpgsqlParameter("@divisioncode", officer.AccessLevel == "Division" ? officer.AccessCode ?? (object)DBNull.Value : DBNull.Value),
                new NpgsqlParameter("@datatype", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = DBNull.Value })
                .AsEnumerable().FirstOrDefault() ?? new DashboardCounts();

            return Json(new { status = true, counts });
        }

        [HttpGet]
        public IActionResult GetApplications(int serviceId, string? type, int pageIndex = 0, int pageSize = 10)
        {
            var officer = GetOfficer();
            if (officer == null) return Json(new { status = false, message = "Officer not found." });

            string? statusFilter = string.IsNullOrWhiteSpace(type) || type.Equals("total", StringComparison.OrdinalIgnoreCase) ? null : type;
            pageSize = Math.Clamp(pageSize, 1, 100);

            var rows = tdb.Database.SqlQueryRaw<OfficerApplicationDto>(
                "SELECT * FROM get_applications_for_officer_test(@role, @accesslevel, @accesscode, @applicationstatus, @serviceid, @pageindex, @pagesize, @ispaginated, @datatype, @division_code)",
                new NpgsqlParameter("@role", officer.Role ?? (object)DBNull.Value),
                new NpgsqlParameter("@accesslevel", officer.AccessLevel ?? (object)DBNull.Value),
                new NpgsqlParameter("@accesscode", officer.AccessCode ?? (object)DBNull.Value),
                new NpgsqlParameter("@applicationstatus", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)statusFilter ?? DBNull.Value },
                new NpgsqlParameter("@serviceid", serviceId),
                new NpgsqlParameter("@pageindex", pageIndex),
                new NpgsqlParameter("@pagesize", pageSize),
                new NpgsqlParameter("@ispaginated", true),
                new NpgsqlParameter("@datatype", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = DBNull.Value },
                new NpgsqlParameter("@division_code", officer.AccessLevel == "Division" ? officer.AccessCode ?? (object)DBNull.Value : DBNull.Value))
                .AsEnumerable().ToList();

            var applications = rows.Select(r => new
            {
                referenceNumber = r.ReferenceNumber,
                applicantName = FindValue(r.FormDetails, "ApplicantName"),
                district = r.DistrictName,
                tehsil = r.TehsilName,
                status = r.Status,
                workflowStatus = r.WorkflowStatus,
                createdAt = r.Created_at
            });

            return Json(new
            {
                status = true,
                total = rows.FirstOrDefault()?.TotalCount ?? 0,
                applications
            });
        }

        /// <summary>
        /// Test-table version of the officer "user details" screen data (what UserDetails.jsx loads):
        /// the application's form details, the previous officers' actions and the current officer's
        /// action form. Corrigendum / withheld data is not part of the sandbox, so it is empty.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetUserDetails(string applicationId)
        {
            var officer = GetOfficer();
            if (officer == null) return Json(new { error = "Officer not found" });

            var app = await tdb.CitizenApplicationsTest.FirstOrDefaultAsync(a => a.Referencenumber == applicationId);
            if (app == null) return Json(new { error = "Application not found" });
            if (!InScope(officer, app)) return Json(new { error = "Application is outside your jurisdiction." });

            var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Serviceid == app.Serviceid);
            var privatedFields = JsonConvert.DeserializeObject<List<string>>(service?.Privatefields ?? "[]") ?? [];
            bool isSanctioned = app.Status == "Sanctioned";

            var formDetails = SafeObject(app.Formdetails);
            dynamic formDetailsDynamic = JsonConvert.DeserializeObject<dynamic>(app.Formdetails ?? "{}")!;
            var officerArray = SafeArray(app.Workflow);
            int currentPlayer = app.Currentplayer ?? 0;

            // Previous officers (everyone before the current step)
            var previous = new List<object>();
            JObject previousAdditionalDetails = new();
            for (int i = 0; i < currentPlayer && i < officerArray.Count; i++)
            {
                var step = officerArray[i];
                string designation = step["designation"]?.ToString() ?? "";
                string accessLevel = step["accessLevel"]?.ToString() ?? "";
                string area = referenceData.GetOfficerArea(accessLevel, formDetailsDynamic);
                var additional = step["additionalDetails"] as JObject;

                var actionFormFields = (step["actionForm"] as JArray ?? new JArray())
                    .OfType<JObject>()
                    .Select(f => new
                    {
                        label = f["label"]?.ToString() ?? "",
                        value = f["value"]?.ToString() ?? "",
                        type = f["type"]?.ToString() ?? ""
                    }).ToList();

                previous.Add(new
                {
                    officerDesignation = designation,
                    officerArea = area,
                    fullOfficerInfo = $"{designation} {area}",
                    status = step["status"]?.ToString() ?? "",
                    remarks = additional?["remarks"]?.ToString() ?? "",
                    recommendation = additional?["recommendation"]?.ToString() ?? "",
                    recommendationRemarks = additional?["recommendationRemarks"]?.ToString() ?? "",
                    additionalDetails = additional ?? new JObject(),
                    actionFormFields,
                    playerIndex = i,
                    actionDate = additional?["actionDate"]?.ToString() ?? ""
                });
                if (i == currentPlayer - 1) previousAdditionalDetails = additional ?? new JObject();
            }

            // Current officer step: mark opened, clear pull flags on neighbours, attach the action form
            JObject currentClone = new();
            bool canTakeAction = false;
            if (currentPlayer >= 0 && currentPlayer < officerArray.Count)
            {
                var currentStep = officerArray[currentPlayer];
                currentStep["openedOnce"] = true;
                var prev = officerArray.ElementAtOrDefault(currentPlayer - 1);
                var next = officerArray.ElementAtOrDefault(currentPlayer + 1);
                if (currentPlayer > 0 && prev != null) prev["canPull"] = false;
                if (next != null) next["canPull"] = false;
                app.Workflow = officerArray.ToString(Formatting.None);
                await tdb.SaveChangesAsync();

                currentClone = (JObject)currentStep.DeepClone();
                canTakeAction = string.Equals(currentStep["designation"]?.ToString(), officer.Role, StringComparison.OrdinalIgnoreCase)
                                && currentStep["status"]?.ToString() == "pending";

                // Action form comes from the service's officer-editable configuration
                if (!string.IsNullOrWhiteSpace(service?.Officereditablefield))
                {
                    int playerId = (int)(currentClone["playerId"] ?? currentPlayer);
                    var configured = JsonConvert.DeserializeObject<List<JObject>>(service.Officereditablefield)?
                        .FirstOrDefault(f => (int?)f["playerId"] == playerId);
                    if (configured?["actionForm"] != null) currentClone["actionForm"] = configured["actionForm"];
                }
                AppendAreaToActionLabels(currentClone, formDetailsDynamic);
            }

            var list = ReorderFormDetails(formDetails);
            ReplaceCodesWithNames(list);

            return Json(new
            {
                list,
                currentOfficerDetails = currentClone,
                hasPending = false,
                privatedFields,
                previousOfficersDetails = previous,
                isSanctioned,
                corrigendum = new
                {
                    hasPendingCorrigendum = false,
                    corrigendumType = "",
                    fieldChanges = new List<object>(),
                    files = new List<string> { "NO FILES" },
                    remarks = "",
                    canTakeAction = false,
                    actions = new List<object>(),
                    currentPlayerIndex = -1,
                    workflow = (JArray?)null
                },
                canTakeAction,
                previousAdditionalDetails
            });
        }

        /// <summary>
        /// Rows for the "Application Movement History" table on the details screen (same response shape
        /// as the real GetApplicationHistory: data / columns / totalRecords), read from actionhistory_test.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetApplicationHistory(string ApplicationId, int pageIndex = 0, int pageSize = 10)
        {
            var officer = GetOfficer();
            if (officer == null) return Json(new { data = new List<object>(), columns = new List<object>(), totalRecords = 0 });

            var app = await tdb.CitizenApplicationsTest.AsNoTracking().FirstOrDefaultAsync(a => a.Referencenumber == ApplicationId);
            if (app == null || !InScope(officer, app)) return NotFound("Application not found.");

            dynamic formDetails = JsonConvert.DeserializeObject<dynamic>(app.Formdetails ?? "{}")!;
            var history = await tdb.ActionhistoryTest.AsNoTracking()
                .Where(h => h.Referencenumber == ApplicationId)
                .OrderBy(h => h.HistoryId)
                .ToListAsync();

            var data = new List<object>();
            int sno = 1;
            foreach (var h in history)
            {
                string taker = h.Actiontaker == "Citizen"
                    ? "Citizen"
                    : $"{h.Actiontaker} {referenceData.GetOfficerAreaForHistory(h.Locationlevel ?? "", h.Locationvalue)}".Trim();
                string taken = h.Actiontaken switch
                {
                    "ReturnToCitizen" => "Returned to citizen for correction",
                    "ReturnToPlayer" => "Returned to previous officer for correction",
                    _ => h.Actiontaken
                };
                data.Add(new { sno = sno++, actionTaker = taker, actionTaken = taken, remarks = h.Remarks ?? "", actionTakenOn = h.Actiontakendate });
            }

            // Current pending step
            var wf = SafeArray(app.Workflow);
            int cp = app.Currentplayer ?? 0;
            if (cp >= 0 && cp < wf.Count && wf[cp]["status"]?.ToString() == "pending")
            {
                string level = wf[cp]["accessLevel"]?.ToString() ?? "";
                data.Add(new
                {
                    sno = sno++,
                    actionTaker = $"{wf[cp]["designation"]} {referenceData.GetOfficerArea(level, formDetails)}".Trim(),
                    actionTaken = "Pending",
                    remarks = (string?)null,
                    actionTakenOn = ""
                });
            }

            var columns = new object[]
            {
                new { header = "S.No", accessorKey = "sno" },
                new { header = "Action Taker", accessorKey = "actionTaker" },
                new { header = "Action Taken", accessorKey = "actionTaken" },
                new { header = "Remarks", accessorKey = "remarks" },
                new { header = "Action Taken On", accessorKey = "actionTakenOn" },
            };

            return Json(new
            {
                data = data.Skip(pageIndex * pageSize).Take(pageSize).ToList(),
                columns,
                totalRecords = data.Count,
                customActions = new { }
            });
        }

        /// <summary>
        /// Same form payload the real officer screen (UserDetails.jsx) posts to /Officer/HandleAction:
        /// applicationId, defaultAction, remarks, additionalDetails (JSON). Mirrors its workflow
        /// handling, but only writes citizen_applications_test: no pool, status snapshots,
        /// notifications, web services or sanction-letter signing.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> HandleAction([FromForm] IFormCollection form)
        {
            var officer = GetOfficer();
            if (officer == null) return Json(new { status = false, response = "Officer not found" });

            string applicationId = form["applicationId"].ToString();
            string action = form["defaultAction"].ToString();
            string remarks = form["remarks"].ToString();
            if (string.IsNullOrWhiteSpace(applicationId) || !Actions.Contains(action))
                return Json(new { status = false, response = action == "PushToPool" ? "Push to pool is not supported in test mode." : "Invalid request." });

            JObject additional = SafeObject(form["additionalDetails"].ToString());
            string declaration = additional["forwardDeclaration"]?.ToString()
                                 ?? additional["Declearation"]?.ToString()
                                 ?? additional["declaration"]?.ToString() ?? "";
            if (declaration == "")
                declaration = additional.Properties()
                    .Where(p => p.Name.Contains("declaration", StringComparison.OrdinalIgnoreCase)
                             || p.Name.Contains("declearation", StringComparison.OrdinalIgnoreCase)
                             || p.Name.Contains("confirmation", StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Value?.ToString() ?? "").FirstOrDefault() ?? "";

            var app = await tdb.CitizenApplicationsTest.FirstOrDefaultAsync(a => a.Referencenumber == applicationId);
            if (app == null) return Json(new { status = false, response = "Application not found" });
            if (!InScope(officer, app)) return Json(new { status = false, response = "Application is outside your jurisdiction." });

            var players = SafeArray(app.Workflow);
            int cp = app.Currentplayer ?? 0;
            if (cp < 0 || cp >= players.Count)
                return Json(new { status = false, response = "Invalid workflow position" });

            if (!string.Equals(players[cp]["designation"]?.ToString(), officer.Role, StringComparison.OrdinalIgnoreCase)
                || players[cp]["status"]?.ToString() != "pending")
                return Json(new { status = false, response = "This application has moved to a different stage. Please refresh." });

            if (action == "Forward" && cp + 1 >= players.Count)
                return Json(new { status = false, response = "Cannot forward: No next officer" });
            if (action == "ReturnToPlayer" && cp <= 0)
                return Json(new { status = false, response = "Cannot return further" });

            switch (action)
            {
                case "Forward":
                    players[cp]["status"] = "forwarded";
                    players[cp]["canPull"] = true;
                    players[cp + 1]["status"] = "pending";
                    players[cp + 1]["detailsConfirmationDeclartion"] = declaration;
                    app.Currentplayer = cp + 1;
                    break;
                case "ReturnToPlayer":
                    players[cp]["status"] = "returned";
                    players[cp]["canPull"] = true;
                    players[cp - 1]["status"] = "pending";
                    app.Currentplayer = cp - 1;
                    break;
                case "ReturnToCitizen":
                    players[cp]["status"] = "returntoedit";
                    players[cp]["canPull"] = true;
                    if (additional["returnFields"] != null)
                    {
                        var appAdditional = SafeObject(app.Additionaldetails);
                        appAdditional["returnFields"] = additional["returnFields"];
                        app.Additionaldetails = appAdditional.ToString(Formatting.None);
                    }
                    break;
                case "Sanction":
                    players[cp]["status"] = "sanctioned";
                    app.Status = "Sanctioned";
                    break;
                case "Reject":
                    players[cp]["status"] = "rejected";
                    app.Status = "Rejected";
                    break;
            }

            players[cp]["remarks"] = remarks;
            players[cp]["completedAt"] = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture);

            var current = (JObject)players[cp];
            if (additional.Count > 0)
            {
                foreach (var name in new[] { "Remarks", "remarks", "Comment", "comment" })
                    additional.Remove(name);
                if (current["additionalDetails"] is not JObject playerAdditional)
                {
                    playerAdditional = new JObject();
                    current["additionalDetails"] = playerAdditional;
                }
                playerAdditional.Merge(additional, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            }
            else current.Remove("additionalDetails");

            app.Workflow = players.ToString(Formatting.None);
            TestHistory.Add(tdb, app.Referencenumber, officer.Role ?? "Officer", action, officer.AccessLevel, officer.AccessCode, remarks);
            await tdb.SaveChangesAsync();
            return Json(new { status = true, response = $"{action} applied." });
        }

        /// <summary>Wipe every test application (all citizens). Sandbox cleanup.</summary>
        [HttpPost]
        public async Task<IActionResult> DeleteAll()
        {
            await tdb.ActionhistoryTest.ExecuteDeleteAsync();
            int n = await tdb.CitizenApplicationsTest.ExecuteDeleteAsync();
            return Json(new { status = true, deleted = n });
        }

        // ── helpers ──────────────────────────────────────────────────────────
        private static bool InScope(OfficerDetailsModal officer, CitizenApplicationsTest app)
        {
            var flat = SafeObject(app.FormdetailsFlat);
            int? district = flat["District"]?.Type == JTokenType.Null ? null : (int?)flat["District"];
            int? tehsil = flat["Tehsil"]?.Type == JTokenType.Null ? null : (int?)flat["Tehsil"];
            switch (officer.AccessLevel)
            {
                case "State": return true;
                case "Division": return app.Division == officer.AccessCode;
                case "District": return district == officer.AccessCode;
                case "Tehsil": return tehsil == officer.AccessCode;
                default: return false;
            }
        }

        private static string? FindValue(string? json, string name)
        {
            var obj = SafeObject(json);
            foreach (var t in obj.DescendantsAndSelf().OfType<JObject>())
                if (string.Equals(t["name"]?.ToString(), name, StringComparison.OrdinalIgnoreCase) && t["value"] != null)
                    return t["value"]!.ToString();
            return null;
        }

        // ── details helpers (test-table copies of the officer screen's presentation logic) ──

        /// <summary>Location, Applicant Details, other sections, Bank Details, Documents (always last).</summary>
        private static JObject ReorderFormDetails(JObject source)
        {
            var docs = source["Documents"] as JArray ?? new JArray();
            var filteredDocs = new JArray(docs.OfType<JObject>().Where(d =>
                !(d["name"]?.ToString() == "Other"
                  && (string.IsNullOrEmpty(d["Enclosure"]?.ToString()) || d["Enclosure"]?.ToString() == "Please Select"))));

            var ordered = new JObject();
            if (source["Location"] != null) ordered["Location"] = source["Location"];
            if (source["Applicant Details"] != null) ordered["Applicant Details"] = source["Applicant Details"];
            foreach (var p in source.Properties())
                if (p.Name is not ("Location" or "Applicant Details" or "Bank Details" or "Documents" or "Declearation"))
                    ordered[p.Name] = p.Value;
            if (source["Bank Details"] != null) ordered["Bank Details"] = source["Bank Details"];
            ordered["Documents"] = filteredDocs;
            return ordered;
        }

        /// <summary>Replaces stored ids (district, tehsil, village, bank…) with their display names.</summary>
        private void ReplaceCodesWithNames(JObject details)
        {
            var lookup = new Dictionary<string, Func<int, string>>
            {
                ["District"] = id => db.District.FirstOrDefault(d => d.Districtid == id)?.Districtname ?? "",
                ["Tehsil"] = id => db.Tswotehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname ?? "",
                ["PresentTehsil"] = id => db.Tehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname ?? "",
                ["PermanentTehsil"] = id => db.Tehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname ?? "",
                ["Muncipality"] = id => db.Muncipalities.FirstOrDefault(m => m.Muncipalityid == id)?.Muncipalityname ?? "",
                ["Block"] = id => db.Blocks.FirstOrDefault(b => b.Blockid == id)?.Blockname ?? "",
                ["HalqaPanchayat"] = id => db.Halqapanchayat.FirstOrDefault(h => h.Halqapanchayatid == id)?.Halqapanchayatname ?? "",
                ["Village"] = id => db.Villages.FirstOrDefault(v => v.Villageid == id)?.Villagename ?? "",
                ["WardNo"] = id => db.Wards.FirstOrDefault(w => w.Wardcode == id)?.Wardno.ToString() ?? "",
                ["BankName"] = id => db.Bank.FirstOrDefault(b => b.Id == id)?.Bankname ?? "",
            };

            void Apply(JObject field)
            {
                string name = field["name"]?.ToString() ?? "";
                if (!int.TryParse(field["value"]?.ToString(), out int code)) return;
                var key = lookup.Keys.FirstOrDefault(k => name.Equals(k, StringComparison.OrdinalIgnoreCase))
                          ?? lookup.Keys.FirstOrDefault(k => name.EndsWith(k, StringComparison.OrdinalIgnoreCase));
                if (key != null) field["value"] = lookup[key](code);
            }

            foreach (var section in details.Properties())
                foreach (var field in section.Value.Children<JObject>())
                {
                    Apply(field);
                    if (field["additionalFields"] is JArray extra)
                        foreach (var f in extra.OfType<JObject>()) Apply(f);
                }
        }

        /// <summary>"Forward to Director" → "Forward to Director <area>" in the action dropdown.</summary>
        private void AppendAreaToActionLabels(JObject officerClone, dynamic formDetails)
        {
            if (officerClone["actionForm"] is not JArray actionForm) return;

            var accessLevels = db.Users
                .Where(u => u.Usertype == "Officer" && u.Additionaldetails != null)
                .AsEnumerable()
                .Select(u => JsonConvert.DeserializeObject<Dictionary<string, dynamic>>(u.Additionaldetails!))
                .Where(d => d != null && d.ContainsKey("AccessLevel"))
                .Select(d => (string)d!["AccessLevel"])
                .Distinct()
                .ToList();

            foreach (var field in actionForm.OfType<JObject>())
                if (field["options"] is JArray options)
                    foreach (var option in options.OfType<JObject>())
                    {
                        string? label = option["label"]?.ToString();
                        if (string.IsNullOrWhiteSpace(label)) continue;
                        foreach (var level in accessLevels)
                            if (label.Contains(level, StringComparison.OrdinalIgnoreCase))
                            {
                                option["label"] = $"{label} {referenceData.GetOfficerArea(level, formDetails)}";
                                break;
                            }
                    }
        }

        private static JArray SafeArray(string? json)
        {
            try { return string.IsNullOrWhiteSpace(json) ? new JArray() : JArray.Parse(json); }
            catch { return new JArray(); }
        }

        private static JObject SafeObject(string? json)
        {
            try { return string.IsNullOrWhiteSpace(json) ? new JObject() : JObject.Parse(json); }
            catch { return new JObject(); }
        }
    }
}
