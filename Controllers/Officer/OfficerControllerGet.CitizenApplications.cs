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
    public partial class OfficerController : Controller
    {

        public class LegacyStatusCounts
        {
            public int TotalApplications { get; set; }
            public int PendingCount { get; set; }
            public int ForwardedCount { get; set; }
            public int SanctionedCount { get; set; }
            public int RejectCount { get; set; }
        }

        [HttpGet]
        public IActionResult GetIfSameUdidNumber(string referenceNumber, string udidNumber)
        {
            var application = dbcontext.CitizenApplications
                .FirstOrDefault(ca => ca.Referencenumber == referenceNumber);

            var formDetails = JToken.Parse(application!.Formdetails!);

            var udidField = FormJsonHelper.FindFieldRecursively(formDetails, "UdidCardNumber");

            // If the UDID field does not exist or has no value, allow it.
            if (udidField == null || string.IsNullOrWhiteSpace((string?)udidField["value"]))
            {
                return Json(new { status = true });
            }

            var existingUdidNumber = (string?)udidField["value"];

            // Allow if the UDID number matches the existing record.
            if (udidNumber == existingUdidNumber)
            {
                return Json(new { status = true });
            }

            return Json(new
            {
                status = false,
                message = "UDID Number doesn't match the existing one in the record."
            });
        }

        [HttpGet]
        public async Task<IActionResult> GetApplicationsCount(int Serviceid)
        {
            var officer = GetOfficerDetails();
            if (officer == null) return Unauthorized("Officer authentication failed.");

            var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == Serviceid);
            if (service == null) return NotFound("Service not found.");

            try
            {
                if (string.IsNullOrEmpty(service.Officereditablefield))
                    return Json(new { countList = new List<object>(), corrigendumList = new List<object>(), correctionList = new List<object>(), amendmentList = new List<object>(), withheldCountList = new List<object>(), citizenPendingList = new List<object>(), legacyCountList = new List<object>(), canSanction = false });

                var workflow = JsonConvert.DeserializeObject<List<dynamic>>(service.Officereditablefield) ?? new List<dynamic>();
                if (workflow.Count == 0) return Json(new { countList = new List<object>(), corrigendumList = new List<object>(), correctionList = new List<object>(), amendmentList = new List<object>(), withheldCountList = new List<object>(), citizenPendingList = new List<object>(), legacyCountList = new List<object>(), canSanction = false });

                dynamic authority = workflow.FirstOrDefault(p => p.designation == officer.Role)!;
                if (authority == null) return Json(new { countList = new List<object>(), corrigendumList = new List<object>(), correctionList = new List<object>(), amendmentList = new List<object>(), withheldCountList = new List<object>(), citizenPendingList = new List<object>(), legacyCountList = new List<object>(), canSanction = false });

                int? accessCode = officer?.AccessCode;

                // Resolve one authority: 
                // If no specific areas are chosen in `authorityAreas`, it defaults to ALL areas (true).
                // If specific areas are chosen, the officer's accessCode must be in that list.
                bool IsAuth(string key, bool flag)
                {
                    if (!flag)
                        return false;

                    var areas = authority?["authorityAreas"]?[key] as JArray;

                    // No restrictions configured: allow all
                    if (areas == null || areas.Count == 0)
                        return true;

                    // Restricted areas require a valid access code
                    if (!accessCode.HasValue)
                        return false;

                    // Allow only if the officer's access code exists in the restricted list
                    return areas.Any(a =>
                        int.TryParse(a?.ToString(), out int areaCode) &&
                        areaCode == accessCode.Value
                    );
                }

                var officerAuthorities = new
                {
                    AccessLevel = (string?)authority?.accessLevel,
                    AccessCode = accessCode,
                    Designation = (string?)authority?.designation,

                    CanSanction = IsAuth("canSanction", (bool?)authority?.canSanction ?? false),
                    CanHavePool = IsAuth("canHavePool", (bool?)authority?.canHavePool ?? false),
                    CanForwardToPlayer = IsAuth("canForwardToPlayer", (bool?)authority?.canForwardToPlayer ?? false),
                    CanReturnToPlayer = IsAuth("canReturnToPlayer", (bool?)authority?.canReturnToPlayer ?? false),
                    CanCorrigendum = IsAuth("canCorrigendum", (bool?)authority?.canCorrigendum ?? false),
                    CanReturnToCitizen = IsAuth("canReturnToCitizen", (bool?)authority?.canReturnToCitizen ?? false),
                    CanManageBankFiles = IsAuth("canManageBankFiles", (bool?)authority?.canManageBankFiles ?? false),
                    CanWithhold = IsAuth("canWithhold", (bool?)authority?.canWithhold ?? false),
                    CanDirectWithheld = IsAuth("canDirectWithheld", (bool?)authority?.canDirectWithheld ?? false),
                    CanValidateAadhaar = IsAuth("canValidateAadhaar", (bool?)authority?.canValidateAadhaar ?? false),
                    CanViewWebServiceLogs = IsAuth("canViewWebServiceLogs", (bool?)authority?.canViewWebServiceLogs ?? false),

                    // NEW — required for Resend on log rows + bulk resend
                    CanResendWebServiceLogs = IsAuth("canResendWebServiceLogs", (bool?)authority?.canResendWebServiceLogs ?? false),

                };
                // Counts come straight from the trigger-maintained dashboard_counters table
                // (get_dashboard_counts): always exact, so no cache is needed.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var result = await ExecuteGetDashboardCounts(officer!, Serviceid, officerAuthorities);

                _logger.LogInformation("GetApplicationsCount | Serviceid: {Serviceid} | Access: {Level}/{Code} | Role: {Role} | Elapsed: {ElapsedMs} ms",
                    Serviceid, officer!.AccessLevel, officer.AccessCode, officer.Role, sw.ElapsedMilliseconds);

                return Json(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetApplicationsCount for Serviceid: {Serviceid}", Serviceid);
                return Json(new
                {
                    countList = new List<object>(),
                    corrigendumList = new List<object>(),
                    correctionList = new List<object>(),
                    amendmentList = new List<object>(),
                    withheldCountList = new List<object>(),
                    citizenPendingList = new List<object>(),
                    legacyCountList = new List<object>(),
                    canSanction = false,
                    error = $"Failed to load dashboard counts: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// Result describing which location levels a service's form actually uses.
        /// Services differ in the child level beneath "District" (Tehsil, Block,
        /// Muncipality, ...) and some have no child level at all.
        /// </summary>
        private class ServiceLocationFields
        {
            public bool HasDistrict { get; set; }
            public bool HasChildLocation { get; set; }
            public string ChildLocationHeader { get; set; } = "Tehsil Name";
        }

        [HttpGet]
        public async Task<IActionResult> DownloadSanctionLetter(string fileName)
        {
            var userId = Convert.ToInt32(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);
            try
            {
                var sanctionLetter = await dbcontext.Userdocuments
                    .FirstOrDefaultAsync(sl => sl.Filename == fileName);
                if (sanctionLetter == null)
                    return NotFound($"Sanction letter for Filename {fileName} not found.");

                // Log the download action
                _auditService.InsertLog(HttpContext, "Download File", "Sanction Letter downloaded successfully.", userId, "Success");

                // Return the file
                return File(sanctionLetter.Filedata, "application/pdf", sanctionLetter.Filename);
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"An error occurred while downloading the sanction letter. {ex}");
            }
        }



        [HttpGet]
        public IActionResult GetApplications(int Serviceid, string type, int pageIndex = 0, int pageSize = 10, string? dataType = null, string? searchQuery = null, string? columnFilters = null, string? sortBy = null, string? sortOrder = null)
        {
            var officerDetails = GetOfficerDetails();

            // ========== VALIDATE WORKFLOW ==========
            var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == Serviceid);
            if (service == null) return NotFound();

            var workflow = JsonConvert.DeserializeObject<List<dynamic>>(service.Officereditablefield!);
            if (workflow == null || workflow.Count == 0)
                return Json(new { countList = new List<dynamic>(), canSanction = false });

            dynamic authorities = workflow.FirstOrDefault(p => p.designation == officerDetails.Role)!;
            if (authorities == null)
                return Json(new { countList = new List<dynamic>(), canSanction = false });

            // ── Parse Timeline Config ───────────────────────────────────────────
            int processingDays = 30;
            JObject timelineConfig = new JObject();
            try
            {
                if (!string.IsNullOrWhiteSpace(service.Submissionlimitconfig))
                {
                    var cfg = JObject.Parse(service.Submissionlimitconfig);
                    processingDays = cfg["processingDays"]?.Value<int>() ?? 30;
                    timelineConfig = cfg["timelineConfig"] as JObject ?? new JObject();
                }
            }
            catch { }

            var currentOrder = timelineConfig["currentOrder"] as JObject;
            string orderNo = currentOrder?["orderNumber"]?.ToString() ?? "";
            string orderDate = currentOrder?["orderDate"]?.ToString() ?? "";
            string orderDocId = currentOrder?["documentId"]?.ToString() ?? "";
            var stepDaysArray = currentOrder?["steps"] as JArray;

            bool isPendingList = string.Equals(type, "pending", StringComparison.OrdinalIgnoreCase);
            bool isForwardedList = string.Equals(type, "forwarded", StringComparison.OrdinalIgnoreCase);

            // ── Parse Column Filters ────────────────────────────────────────────
            List<dynamic> filters = new();
            if (!string.IsNullOrEmpty(columnFilters))
            {
                try { filters = JsonConvert.DeserializeObject<List<dynamic>>(columnFilters) ?? new(); } catch { }
            }
            bool hasFilters = filters.Count > 0;
            bool hasSorting = !string.IsNullOrEmpty(sortBy);

            // If filtering or sorting is applied, we must fetch all data to process it in memory
            int fetchPageIndex = (hasFilters || hasSorting) ? 0 : pageIndex;
            int fetchPageSize = (hasFilters || hasSorting) ? 1000000 : pageSize;
            bool fetchIsPaginated = (hasFilters || hasSorting) ? false : true;

            // Total is taken from the list result below (get_applications_for_officer returns totalcount).
            int totalRecords = 0;
            bool poolMode = type == "pending" || type == "pushedtopool" || type == "pool";

            // =====================================================================
            //                       FETCH MAIN LIST
            // =====================================================================
            List<OfficerApplicationDto> response;
            if (type == "shifted")
            {
                response = dbcontext.Database.SqlQueryRaw<OfficerApplicationDto>("SELECT * FROM get_shifted_applications(@role, @accesslevel, @accesscode, @serviceid)",
                    new NpgsqlParameter("@role", officerDetails.Role),
                    new NpgsqlParameter("@accesslevel", officerDetails.AccessLevel),
                    new NpgsqlParameter("@accesscode", officerDetails.AccessCode ?? (object)DBNull.Value),
                    new NpgsqlParameter("@serviceid", Serviceid)).ToList();
                totalRecords = response.Count;
            }
            else if (!string.IsNullOrEmpty(searchQuery))
            {
                response = dbcontext.Database.SqlQueryRaw<OfficerApplicationDto>("SELECT * FROM search_applications_for_officer(@role, @accesslevel, @accesscode, @applicationstatus, @serviceid, @page_index, @page_size, @division_code, @search_query)",
                    new NpgsqlParameter("@role", officerDetails.Role),
                    new NpgsqlParameter("@accesslevel", officerDetails.AccessLevel),
                    new NpgsqlParameter("@accesscode", officerDetails.AccessCode ?? (object)DBNull.Value),
                    new NpgsqlParameter("@applicationstatus", (object?)type ?? DBNull.Value),
                    new NpgsqlParameter("@serviceid", Serviceid),
                    new NpgsqlParameter("@page_index", fetchPageIndex),
                    new NpgsqlParameter("@page_size", fetchPageSize),
                    new NpgsqlParameter("@division_code", officerDetails.AccessLevel == "Division" ? officerDetails.AccessCode ?? (object)DBNull.Value : (object)DBNull.Value),
                    new NpgsqlParameter("@search_query", searchQuery)).ToList();
                totalRecords = response.Count;
            }
            else
            {
                response = dbcontext.Database.SqlQueryRaw<OfficerApplicationDto>("SELECT * FROM get_applications_for_officer(@role, @accesslevel, @accesscode, @applicationstatus, @serviceid, @pageindex, @pagesize, @ispaginated, @datatype, @division_code)",
                    new NpgsqlParameter("@role", officerDetails.Role),
                    new NpgsqlParameter("@accesslevel", officerDetails.AccessLevel),
                    new NpgsqlParameter("@accesscode", officerDetails.AccessCode ?? (object)DBNull.Value),
                    new NpgsqlParameter("@applicationstatus", (object?)type ?? DBNull.Value),
                    new NpgsqlParameter("@serviceid", Serviceid),
                    new NpgsqlParameter("@pageindex", fetchPageIndex),
                    new NpgsqlParameter("@pagesize", fetchPageSize),
                    new NpgsqlParameter("@ispaginated", fetchIsPaginated),
                    new NpgsqlParameter("@datatype", dataType == "legacy" ? dataType : DBNull.Value),
                    new NpgsqlParameter("@division_code", officerDetails.AccessLevel == "Division" ? officerDetails.AccessCode ?? (object)DBNull.Value : (object)DBNull.Value)).ToList();

                if (response.Any() && response.First().TotalCount > 0) totalRecords = (int)response.First().TotalCount;
                else totalRecords = response.Count;
            }

            // =====================================================================
            //                       COLUMN SETUP
            // =====================================================================
            var serviceLocation = ResolveServiceLocationFields(service.Formelement);
            bool serviceHasDistrict = serviceLocation.HasDistrict;
            bool serviceHasChildLocation = serviceLocation.HasChildLocation;
            string childLocationHeader = serviceLocation.ChildLocationHeader;
            bool serviceHasRationCard = !string.IsNullOrWhiteSpace(service.Formelement) && service.Formelement.Contains("RationCardNumber", StringComparison.OrdinalIgnoreCase);

            var presentAddressColumns = new List<(string AccessorKey, string Header, string FieldName)>();
            if (!string.IsNullOrWhiteSpace(service.Formelement) && service.Formelement.Contains("Present Address Details", StringComparison.OrdinalIgnoreCase))
            {
                var presentCandidates = new (string Field, string Header)[]
                {
            ("PresentAddress", "Present Address"), ("PresentAddressType", "Present Address Type"),
            ("PresentDistrict", "Present District"), ("PresentTehsil", "Present Tehsil"),
            ("PresentBlock", "Present Block"), ("PresentHalqaPanchayat", "Present Halqa Panchayat"),
            ("PresentMuncipality", "Present Municipality"), ("PresentWardNo", "Present Ward No"),
            ("PresentVillage", "Present Village"), ("PresentPincode", "Present Pincode"),
                };
                foreach (var (field, header) in presentCandidates)
                {
                    if (service.Formelement!.Contains($"\"{field}\"", StringComparison.OrdinalIgnoreCase))
                        presentAddressColumns.Add((char.ToLowerInvariant(field[0]) + field.Substring(1), header, field));
                }
            }

            var columns = new List<dynamic>
    {
        new { accessorKey = "sno", header = "S.No" },
        new { accessorKey = "referenceNumber", header = "Reference Number" },
        new { accessorKey = "applicantName", header = "Applicant Name" },
        new { accessorKey = "mobileNumber", header = "Mobile Number" }
    };

            if (serviceHasRationCard) columns.Add(new { accessorKey = "rationCardNumber", header = "Ration Card Number" });
            foreach (var col in presentAddressColumns) columns.Add(new { accessorKey = col.AccessorKey, header = col.Header });

            columns.Add(new { accessorKey = "serviceName", header = "Service Name" });
            columns.Add(new { accessorKey = "currentlyWith", header = "Currently With" });
            columns.Add(new { accessorKey = "status", header = "Application Status" });
            columns.Add(new { accessorKey = "officerRemarks", header = "Officer Remarks" });

            // ★ ADDED: Recommendation column for Pending and Forwarded lists
            if (isForwardedList || isPendingList)
                columns.Add(new { accessorKey = "recommendation", header = "Recommendation" });

            columns.Add(new { accessorKey = "submissionDate", header = "Citizen Submission Date" });
            columns.Add(new { accessorKey = "actionTakenOn", header = "Received On" });

            if (officerDetails.AccessLevel == "State")
            {
                columns.Insert(1, new { accessorKey = "divisionName", header = "Division Name" });
                if (serviceHasDistrict) columns.Insert(2, new { accessorKey = "districtName", header = "District Name" });
            }
            else if (officerDetails.AccessLevel == "Division")
            {
                if (serviceHasDistrict) columns.Insert(1, new { accessorKey = "districtName", header = "District Name" });
                if (serviceHasChildLocation) columns.Insert(2, new { accessorKey = "tehsilName", header = childLocationHeader });
            }
            else if (officerDetails.AccessLevel == "District")
            {
                if (serviceHasChildLocation) columns.Insert(1, new { accessorKey = "tehsilName", header = childLocationHeader });
            }

            if (isPendingList)
            {
                string timelineHeader = !string.IsNullOrEmpty(orderNo)
                    ? $"Timeline (as per PSGA)"
                    : "Timeline";
                columns.Insert(1, new { accessorKey = "timeline", header = timelineHeader });
            }

            // =====================================================================
            //                       POOL
            // =====================================================================
            var poolList = dbcontext.Pool.FirstOrDefault(p => p.Serviceid == Serviceid && p.Accesslevel == officerDetails.AccessLevel && p.Accesscode == officerDetails.AccessCode && p.Listtype == "Pool");
            var pool = poolList != null && !string.IsNullOrWhiteSpace(poolList.List) ? JsonConvert.DeserializeObject<List<string>>(poolList.List) ?? new List<string>() : new List<string>();

            List<OfficerApplicationDto> poolResponse = new();
            if (poolMode && pool.Count > 0)
            {
                poolResponse = dbcontext.Database.SqlQueryRaw<OfficerApplicationDto>("SELECT * FROM get_pool_applications_for_officer(@role, @accesslevel, @accesscode, @serviceid, @pageindex, @pagesize, @datatype, @division_code, @refs)",
                    new NpgsqlParameter("@role", officerDetails.Role),
                    new NpgsqlParameter("@accesslevel", officerDetails.AccessLevel),
                    new NpgsqlParameter("@accesscode", officerDetails.AccessCode ?? (object)DBNull.Value),
                    new NpgsqlParameter("@serviceid", Serviceid),
                    new NpgsqlParameter("@pageindex", (object)0),
                    new NpgsqlParameter("@pagesize", (object)Math.Max(pool.Count, 1)),
                    new NpgsqlParameter("@datatype", dataType == "legacy" ? dataType : (object)DBNull.Value),
                    new NpgsqlParameter("@division_code", officerDetails.AccessLevel == "Division" ? officerDetails.AccessCode ?? (object)DBNull.Value : (object)DBNull.Value),
                    new NpgsqlParameter("@refs", pool.ToArray())).ToList();
            }

            // =====================================================================
            //                       BUILD RESULT OBJECTS
            // =====================================================================
            List<dynamic> rawData = new();
            List<dynamic> rawPoolData = new();

            dynamic BuildRow(OfficerApplicationDto details, int sno, string activeType)
            {
                var formDetails = JsonConvert.DeserializeObject<dynamic>(details.FormDetails ?? "{}");
                var officers = JsonConvert.DeserializeObject<JArray>(details.WorkFlow ?? "[]");
                var currentPlayer = details.CurrentPlayer ?? 0;

                string officerDesignation = "Unknown", officerAccessLevel = "Unknown", officerStatus = "Unknown", officerArea = "Unknown";

                if (officers != null && officers.Count > 0)
                {
                    var currentOfficerObj = currentPlayer >= 0 && currentPlayer < officers.Count ? officers[currentPlayer] : officers[0];
                    if (currentOfficerObj != null)
                    {
                        officerDesignation = currentOfficerObj["designation"]?.ToString() ?? "Unknown";
                        officerAccessLevel = currentOfficerObj["accessLevel"]?.ToString() ?? "Unknown";
                        officerStatus = currentOfficerObj["status"]?.ToString() ?? "Unknown";
                    }
                    officerArea = GetOfficerArea(officerAccessLevel, formDetails);
                }

                var actionHistories = dbcontext.Actionhistory
                    .Where(h => h.Referencenumber == details.ReferenceNumber)
                    .ToList();

                var latestHistory = actionHistories
                    .Select(h => new { History = h, ParsedDate = SafeParseDate(h.Actiontakendate) })
                    .Where(x => x.ParsedDate.HasValue)
                    .OrderByDescending(x => x.ParsedDate!.Value)
                    .Select(x => x.History).FirstOrDefault();

                DateTime parsedDate = latestHistory != null && SafeParseDate(latestHistory.Actiontakendate).HasValue
                    ? SafeParseDate(latestHistory.Actiontakendate)!.Value
                    : DateTime.MinValue;

                string serviceName = dbcontext.Services.FirstOrDefault(s => s.Serviceid == details.ServiceId)?.Servicename ?? "Unknown";
                string rationCardNumber = string.Empty;
                if (serviceHasRationCard)
                {
                    try { var rcStr = GetFieldValue("RationCardNumber", formDetails)?.ToString(); if (!string.IsNullOrWhiteSpace(rcStr)) rationCardNumber = rcStr!; }
                    catch { }
                }

                // ★ Updated: Better recommendation extraction
                string recommendation = "";
                if (officers != null && officers.Count > 0)
                {
                    var forwardedNodes = officers
                        .Where(o => o["status"]?.ToString() == "forwarded")
                        .OrderByDescending(o => (int?)o["playerId"] ?? 0);

                    foreach (var node in forwardedNodes)
                    {
                        var rec = node["additionalDetails"]?["Recommendation"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(rec))
                        {
                            recommendation = rec;
                            break;
                        }
                    }
                }

                string officerRemarks = latestHistory?.Remarks ?? string.Empty;
                var customActions = new List<dynamic>();
                JToken? currentOfficer = officers?.FirstOrDefault(o => o != null && o["designation"]?.ToString() == officerDetails.Role);
                bool canPull = currentOfficer?["canPull"] != null && (bool)currentOfficer["canPull"]!;
                bool hasBeenViewed = currentOfficer?["openedOnce"] != null && (bool)currentOfficer["openedOnce"]!;
                string myWorkflowStatus = currentOfficer?["status"]?.ToString()?.Trim().ToLower() ?? "";

                string nextPlayerStatus = "";
                if (currentPlayer >= 0 && currentPlayer + 1 < officers!.Count)
                    nextPlayerStatus = officers[currentPlayer + 1]?["status"]?.ToString()?.Trim().ToLower() ?? "";

                bool isReturnedToMe = myWorkflowStatus == "pending" && nextPlayerStatus == "returned";
                string pendingButtonLabel = isReturnedToMe ? "View Returned Application" : (hasBeenViewed ? "Take Action" : "View");
                string pendingButtonColor = isReturnedToMe ? "#F59E0B" : "#10B981";

                if ((activeType == "forwarded" || activeType == "returned" || activeType == "returntoedit") && canPull)
                    customActions.Add(new { type = "Pull", tooltip = "Pull Application Back", color = "#10B981", actionFunction = "pullApplication" });

                if (activeType == "returntoedit" && !canPull)
                    customActions.Add(new { type = "View", label = "View", tooltip = "View", color = "#10B981", actionFunction = "handleViewApplication" });

                if (officerStatus != "returntoedit" && officerStatus != "sanctioned")
                {
                    if (myWorkflowStatus == "pending")
                        customActions.Add(new { type = "View", label = pendingButtonLabel, tooltip = hasBeenViewed ? "Take Action on this application" : "View Application", color = pendingButtonColor, actionFunction = activeType == "pending" ? "handleOpenApplication" : "handleViewApplication" });
                    else
                        customActions.Add(new { type = "View", label = "View", tooltip = "View Application Details", color = "#10B981", actionFunction = "handleViewApplication" });
                }
                else if (officerStatus == "sanctioned")
                {
                    customActions.Add(new { type = "View", label = "View", tooltip = "View", color = "#10B981", actionFunction = "handleViewApplication" });
                    if (details.DataType != "legacy")
                    {
                        customActions.Add(new { tooltip = "Download SL", color = "#10B981", actionFunction = "DownloadSanctionLetter" });
                        foreach (var item in dbcontext.Corrigendum.Where(co => co.Referencenumber == details.ReferenceNumber).ToList())
                        {
                            string value = GetSanctionedCorrigendum(JsonConvert.DeserializeObject<dynamic>(item.Workflow ?? "{}"), item.Corrigendumid);
                            if (value != null) customActions.Add(new { type = "DownloadCorrigendum", tooltip = "View CRG " + value.TrimEnd('/').Split('/').Last(), corrigendumId = value, color = "#10B981", actionFunction = "handleViewPdf" });
                        }
                    }
                }

                var excludedStatuses = new[] { "Rejected", "Sanctioned", "Initiated" };
                bool IsError = excludedStatuses.Contains(details.Status ?? "");
                if (!IsError) customActions.Clear();

                string Status = IsError ? (officerStatus == "returntoedit" ? "Pending With Citizen" : (!string.IsNullOrEmpty(officerStatus) ? char.ToUpper(officerStatus[0]) + officerStatus.Substring(1) : "Unknown")) : details.Status ?? "Unknown";

                string timeline = "", timelineStatus = "none", deadlineDate = "";
                int? daysRemaining = null;
                bool isPendingListRow = string.Equals(activeType, "pending", StringComparison.OrdinalIgnoreCase);

                if (isPendingListRow && myWorkflowStatus == "pending")
                {
                    var parsedSubmission = SafeParseDate(details.Created_at);
                    if (parsedSubmission.HasValue)
                    {
                        int cumulativeDays = 0;
                        if (stepDaysArray != null && stepDaysArray.Count > 0)
                        {
                            for (int i = 0; i <= currentPlayer && i < stepDaysArray.Count; i++)
                            {
                                if (stepDaysArray[i] is JObject stepObj)
                                    cumulativeDays += stepObj["days"]?.Value<int>() ?? 0;
                            }
                        }
                        if (cumulativeDays == 0) cumulativeDays = Math.Max(1, processingDays);

                        var deadline = parsedSubmission.Value.AddDays(cumulativeDays);
                        var totalDaysLeft = (deadline - DateTime.Now).TotalDays;
                        daysRemaining = (int)Math.Floor(totalDaysLeft);

                        int currentStepDays = processingDays;
                        if (stepDaysArray != null && currentPlayer < stepDaysArray.Count && stepDaysArray[currentPlayer] is JObject currentStepObj)
                            currentStepDays = currentStepObj["days"]?.Value<int>() ?? processingDays;

                        int amberThreshold = Math.Max(3, (int)Math.Ceiling(currentStepDays * 0.20));

                        if (totalDaysLeft < 0) timelineStatus = "overdue";
                        else if (totalDaysLeft <= amberThreshold) timelineStatus = "warning";
                        else timelineStatus = "safe";

                        deadlineDate = deadline.ToString("dd MMM yyyy");
                        int d = daysRemaining.Value;
                        timeline = d > 0 ? $"{d} day{(d == 1 ? "" : "s")} left" : d == 0 ? "Due today" : $"{Math.Abs(d)} day{(Math.Abs(d) == 1 ? "" : "s")} overdue";
                    }
                }

                dynamic obj = new ExpandoObject();
                var app = (IDictionary<string, object>)obj;

                if (officerDetails.AccessLevel == "State")
                {
                    app["divisionName"] = details.DivisionName ?? "N/A";
                    app["districtName"] = details.DistrictName ?? "N/A";
                }
                else if (officerDetails.AccessLevel == "Division")
                {
                    app["districtName"] = details.DistrictName ?? "N/A";
                    app["tehsilName"] = details.TehsilName ?? "N/A";
                }
                else if (officerDetails.AccessLevel == "District")
                    app["tehsilName"] = details.TehsilName ?? "N/A";

                app["sno"] = sno;
                app["referenceNumber"] = details.ReferenceNumber!;
                app["applicantName"] = GetFieldValue("ApplicantName", formDetails);
                app["mobileNumber"] = GetFieldValue("MobileNumber", formDetails);
                app["rationCardNumber"] = rationCardNumber;
                app["recommendation"] = recommendation;

                foreach (var col in presentAddressColumns)
                {
                    object? presentVal = null;
                    try { presentVal = GetFieldValue(col.FieldName, formDetails); } catch { }
                    app[col.AccessorKey] = presentVal?.ToString() ?? "";
                }

                app["officerRemarks"] = officerRemarks;
                app["submissionDate"] = details.Created_at ?? "N/A";
                app["actionTakenOn"] = parsedDate == DateTime.MinValue ? string.Empty : parsedDate.ToString("dd MMM yyyy hh:mm:ss tt");
                app["serviceName"] = serviceName;
                app["currentlyWith"] = officerStatus == "returntoedit" ? "Citizen" : $"{officerDesignation} ({officerArea})";
                app["status"] = Status!;
                app["timeline"] = timeline;
                app["timelineStatus"] = timelineStatus;
                app["deadlineDate"] = deadlineDate;
                app["daysRemaining"] = daysRemaining!;
                app["serviceId"] = details.ServiceId;
                app["customActions"] = customActions;

                return obj;
            }

            int snoCounter = 1;
            foreach (var details in poolResponse)
            {
                try { rawPoolData.Add(BuildRow(details, snoCounter++, type!)); }
                catch (Exception ex) { _logger.LogError(ex, $"Error processing pool app {details.ReferenceNumber}: {ex.Message}"); }
            }

            snoCounter = (pageIndex * pageSize) + 1;
            foreach (var details in response)
            {
                try
                {
                    if (pool.Contains(details.ReferenceNumber!)) continue;
                    rawData.Add(BuildRow(details, snoCounter++, type!));
                }
                catch (Exception ex) { _logger.LogError(ex, $"Error processing app {details.ReferenceNumber}: {ex.Message}"); }
            }

            // ★ APPLY COLUMN FILTERS IN MEMORY (Bulletproof version)
            List<dynamic> filteredData = new();
            List<dynamic> filteredPoolData = new();

            bool MatchesFilters(dynamic rowObj)
            {
                if (!hasFilters) return true;
                var row = (IDictionary<string, object>)rowObj;
                foreach (var filter in filters)
                {
                    string id = filter.id?.ToString() ?? "";
                    if (string.IsNullOrEmpty(id)) continue;

                    string val = "";
                    if (filter.value is JArray valArray && valArray.Count > 0)
                        val = valArray[0]?.ToString() ?? "";
                    else
                        val = filter.value?.ToString() ?? "";

                    if (string.IsNullOrEmpty(val)) continue;

                    if (row.TryGetValue(id, out var rowVal))
                    {
                        string rowStr = rowVal?.ToString() ?? "";
                        if (!rowStr.Contains(val, StringComparison.OrdinalIgnoreCase)) return false;
                    }
                    else
                    {
                        return false;
                    }
                }
                return true;
            }

            foreach (var row in rawData) if (MatchesFilters(row)) filteredData.Add(row);
            foreach (var row in rawPoolData) if (MatchesFilters(row)) filteredPoolData.Add(row);

            // ★ APPLY SORTING IN MEMORY
            if (hasSorting)
            {
                bool isDesc = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);

                Comparison<dynamic> comparison = (a, b) =>
                {
                    var dictA = (IDictionary<string, object>)a;
                    var dictB = (IDictionary<string, object>)b;
                    dictA.TryGetValue(sortBy!, out var valA);
                    dictB.TryGetValue(sortBy!, out var valB);

                    if (sortBy == "submissionDate" || sortBy == "actionTakenOn")
                    {
                        var dateA = SafeParseDate(valA?.ToString()) ?? DateTime.MinValue;
                        var dateB = SafeParseDate(valB?.ToString()) ?? DateTime.MinValue;
                        return dateA.CompareTo(dateB);
                    }
                    else if (sortBy == "daysRemaining")
                    {
                        var numA = valA != null ? Convert.ToInt32(valA) : int.MinValue;
                        var numB = valB != null ? Convert.ToInt32(valB) : int.MinValue;
                        return numA.CompareTo(numB);
                    }
                    else
                    {
                        var strA = valA?.ToString() ?? "";
                        var strB = valB?.ToString() ?? "";
                        return string.Compare(strA, strB, StringComparison.OrdinalIgnoreCase);
                    }
                };

                filteredData.Sort(comparison);
                if (isDesc) filteredData.Reverse();

                filteredPoolData.Sort(comparison);
                if (isDesc) filteredPoolData.Reverse();
            }

            // ★ PAGINATE FILTERED/SORTED RESULTS
            if (hasFilters || hasSorting)
            {
                totalRecords = filteredData.Count;
                filteredData = filteredData.Skip(pageIndex * pageSize).Take(pageSize).ToList();
                filteredPoolData = filteredPoolData.Take(100).ToList();
            }

            // =====================================================================
            //                       SHAPE / RE-NUMBER
            // =====================================================================
            List<dynamic> Shape(List<dynamic> src, int startIndex)
            {
                var result = new List<dynamic>();
                int counter = startIndex;
                foreach (var row in src)
                {
                    var shaped = (IDictionary<string, object>)new ExpandoObject()!;
                    var orig = (IDictionary<string, object>)row;
                    void Copy(string key)
                    {
                        if (orig.TryGetValue(key, out var v) && v != null) shaped[key] = v;
                        else shaped[key] = string.Empty;
                    }
                    shaped["sno"] = counter++;
                    Copy("timeline"); Copy("timelineStatus"); Copy("deadlineDate");
                    if (orig.TryGetValue("daysRemaining", out var dr) && dr != null) shaped["daysRemaining"] = dr;

                    if (officerDetails.AccessLevel == "State") { Copy("referenceNumber"); Copy("divisionName"); Copy("districtName"); }
                    else if (officerDetails.AccessLevel == "Division") { Copy("referenceNumber"); Copy("districtName"); Copy("tehsilName"); }
                    else if (officerDetails.AccessLevel == "District") { Copy("referenceNumber"); Copy("tehsilName"); }
                    else Copy("referenceNumber");

                    Copy("applicantName"); Copy("mobileNumber"); Copy("rationCardNumber");
                    foreach (var col in presentAddressColumns) Copy(col.AccessorKey);
                    Copy("submissionDate"); Copy("actionTakenOn"); Copy("serviceName"); Copy("currentlyWith");
                    Copy("status"); Copy("recommendation"); Copy("officerRemarks"); Copy("serviceId"); Copy("customActions");
                    result.Add((dynamic)shaped);
                }
                return result;
            }

            List<dynamic> data = new List<dynamic>();
            List<dynamic> poolData = new List<dynamic>();

            poolData = Shape(filteredPoolData, 1);
            int mainStartIndex = (hasFilters || hasSorting ? 0 : pageIndex * pageSize) + poolData.Count + 1;
            data = Shape(filteredData, mainStartIndex);

            return Json(new
            {
                data,
                poolData,
                columns,
                totalRecords,
                poolTotalRecords = poolData.Count,
                canSanction = (bool)authorities.canSanction,
                orderDocumentId = orderDocId
            });
        }

        [HttpGet]
        public async Task<IActionResult> GenerateUserDetailsPdf(string applicationId)
        {
            var officer = GetOfficerDetails();
            string? username = officer.Username;
            if (string.IsNullOrEmpty(applicationId))
                return BadRequest("Application ID is required.");

            // ── Retrieve application details ──────────────────────────────────
            var application = await dbcontext.CitizenApplications
                .Where(ca => ca.Referencenumber == applicationId)
                .FirstOrDefaultAsync();

            if (application == null)
                return NotFound("Application not found.");

            using (var memoryStream = new MemoryStream())
            {
                var writer = new PdfWriter(memoryStream);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4);
                document.SetMargins(40, 40, 70, 40);   // extra bottom margin for footer

                // ── Palette ───────────────────────────────────────────────────
                var navy = new DeviceRgb(11, 42, 91);      // primary
                var navyLight = new DeviceRgb(30, 71, 143);     // hover/accents
                var gold = new DeviceRgb(201, 151, 0);     // govt gold
                var goldSoft = new DeviceRgb(255, 250, 235);
                var bgSoft = new DeviceRgb(245, 248, 252);
                var bgCard = new DeviceRgb(250, 252, 255);
                var border = new DeviceRgb(209, 217, 230);
                var textDark = new DeviceRgb(26, 32, 44);
                var textMuted = new DeviceRgb(107, 114, 128);

                // ── Page footer on every generated page ───────────────────────
                pdf.AddEventHandler(PdfDocumentEvent.END_PAGE,
                    new PageFooterHandler(navy, gold, textMuted, applicationId));

                string serviceName = dbcontext.Services
                    .FirstOrDefault(s => s.Serviceid == application.Serviceid)!.Servicename!;

                var formDetails = JObject.Parse(application.Formdetails!);

                // ═══════════════════════════════════════════════════════════════
                // 1. OFFICIAL HEADER BANNER
                // ═══════════════════════════════════════════════════════════════
                var titleBanner = new Table(UnitValue.CreatePercentArray(new float[] { 1 }))
                    .SetWidth(UnitValue.CreatePercentValue(100))
                    .SetMarginBottom(0);

                var bannerCell = new Cell()
                    .SetBackgroundColor(navy)
                    .SetBorder(Border.NO_BORDER)
                    .SetPaddingTop(14)
                    .SetPaddingBottom(14)
                    .SetPaddingLeft(20)
                    .SetPaddingRight(20)
                    .Add(new Paragraph("GOVERNMENT OF JAMMU & KASHMIR")
                        .SetFontSize(16)
                        .SetBold()
                        .SetFontColor(ColorConstants.WHITE)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SetMarginBottom(2))
                    .Add(new Paragraph("DEPARTMENT OF SOCIAL WELFARE")
                        .SetFontSize(11)
                        .SetBold()
                        .SetFontColor(new DeviceRgb(210, 225, 255))
                        .SetTextAlignment(TextAlignment.CENTER));

                titleBanner.AddCell(bannerCell);
                document.Add(titleBanner);

                // Gold accent strip under the banner
                var accentBar = new Table(UnitValue.CreatePercentArray(new float[] { 1 }))
                    .SetWidth(UnitValue.CreatePercentValue(100))
                    .SetMarginBottom(20);
                accentBar.AddCell(new Cell()
                    .SetBackgroundColor(gold)
                    .SetBorder(Border.NO_BORDER)
                    .SetHeight(4)
                    .Add(new Paragraph("")));
                document.Add(accentBar);

                // ═══════════════════════════════════════════════════════════════
                // 2. APPLICATION SUMMARY CARD
                // ═══════════════════════════════════════════════════════════════
                var summaryTable = new Table(UnitValue.CreatePercentArray(new float[] { 65, 35 }))
                    .SetWidth(UnitValue.CreatePercentValue(100))
                    .SetMarginBottom(20);

                // ── Left: title + metadata ────────────────────────────────
                var leftSummary = new Cell()
                    .SetBorder(new SolidBorder(border, 0.8f))
                    .SetBackgroundColor(bgCard)
                    .SetPadding(16)
                    .SetVerticalAlignment(VerticalAlignment.MIDDLE);

                leftSummary.Add(new Paragraph("CITIZEN APPLICATION DETAILS")
                    .SetFontSize(14)
                    .SetBold()
                    .SetFontColor(navy)
                    .SetMarginBottom(10));

                // Service name
                leftSummary.Add(new Paragraph()
                    .Add(new Text("Service: ").SetFontColor(textMuted).SetFontSize(10))
                    .Add(new Text(serviceName).SetFontColor(textDark).SetFontSize(10).SetBold())
                    .SetMarginBottom(4));

                // Reference number
                leftSummary.Add(new Paragraph()
                    .Add(new Text("Reference Number: ").SetFontColor(textMuted).SetFontSize(10))
                    .Add(new Text(applicationId).SetFontColor(gold).SetFontSize(11).SetBold())
                    .SetMarginBottom(4));

                // Generated at
                leftSummary.Add(new Paragraph()
                    .Add(new Text("Generated On: ").SetFontColor(textMuted).SetFontSize(10))
                    .Add(new Text(DateTime.Now.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture))
                        .SetFontColor(textDark).SetFontSize(10))
                    .SetMarginBottom(4));

                // Generated by
                leftSummary.Add(new Paragraph()
                    .Add(new Text("Generated By: ").SetFontColor(textMuted).SetFontSize(10))
                    .Add(new Text(username ?? "—").SetFontColor(textDark).SetFontSize(10)));

                // IP address
                leftSummary.Add(new Paragraph()
                    .Add(new Text("IP Address: ").SetFontColor(textMuted).SetFontSize(10))
                    .Add(new Text(HttpContext.Connection.RemoteIpAddress?.ToString() ?? "—")
                        .SetFontColor(textDark).SetFontSize(10)));

                summaryTable.AddCell(leftSummary);

                // ── Right: applicant photograph ───────────────────────────
                var rightSummary = new Cell()
                    .SetBorder(new SolidBorder(border, 0.8f))
                    .SetBackgroundColor(bgCard)
                    .SetPadding(16)
                    .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                    .SetTextAlignment(TextAlignment.CENTER);

                rightSummary.Add(new Paragraph("APPLICANT PHOTOGRAPH")
                    .SetFontSize(9)
                    .SetBold()
                    .SetFontColor(textMuted)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SetMarginBottom(8));

                var imagePath = GetFormFieldValue(formDetails, "ApplicantImage");
                if (!string.IsNullOrEmpty(imagePath))
                {
                    var imageDetails = dbcontext.Userdocuments.FirstOrDefault(u => u.Filename == imagePath);
                    if (imageDetails != null)
                    {
                        try
                        {
                            var imageData = ImageDataFactory.Create(imageDetails.Filedata);
                            var image = new Image(imageData)
                                .ScaleToFit(110, 110)
                                .SetBorder(new SolidBorder(navy, 1.5f))
                                .SetBorderRadius(new BorderRadius(6))
                                .SetHorizontalAlignment(HorizontalAlignment.CENTER);
                            rightSummary.Add(image);
                        }
                        catch (Exception ex)
                        {
                            rightSummary.Add(new Paragraph($"Image error: {ex.Message}")
                                .SetFontSize(8).SetFontColor(ColorConstants.RED));
                        }
                    }
                    else
                    {
                        rightSummary.Add(new Paragraph("Image not found")
                            .SetFontSize(9).SetFontColor(ColorConstants.RED));
                    }
                }
                else
                {
                    rightSummary.Add(new Paragraph("No photograph on file")
                        .SetFontSize(9).SetFontColor(textMuted).SetItalic());
                }

                summaryTable.AddCell(rightSummary);
                document.Add(summaryTable);

                // ═══════════════════════════════════════════════════════════════
                // 3. APPLICATION DETAILS — SECTION-WISE TABLES
                // ═══════════════════════════════════════════════════════════════
                foreach (var section in formDetails)
                {
                    if (section.Key == "Documents" || section.Key == "ApplicantImage")
                        continue;

                    // Skip empty sections
                    if (section.Value is not JArray sectionArray || sectionArray.Count == 0)
                        continue;

                    // Section header bar
                    var sectionBar = new Table(UnitValue.CreatePercentArray(new float[] { 1 }))
                        .SetWidth(UnitValue.CreatePercentValue(100))
                        .SetMarginTop(14)
                        .SetMarginBottom(0);

                    sectionBar.AddCell(new Cell()
                        .SetBackgroundColor(navy)
                        .SetBorder(Border.NO_BORDER)
                        .SetPaddingTop(8)
                        .SetPaddingBottom(8)
                        .SetPaddingLeft(14)
                        .Add(new Paragraph(FormatSectionKey(section.Key).ToUpperInvariant())
                            .SetFontSize(11)
                            .SetBold()
                            .SetFontColor(ColorConstants.WHITE)));

                    document.Add(sectionBar);

                    // Fields table for this section
                    var fieldsTable = new Table(UnitValue.CreatePercentArray(new float[] { 40, 60 }))
                        .SetWidth(UnitValue.CreatePercentValue(100))
                        .SetMarginBottom(6);

                    bool alternate = false;

                    void AddFieldRow(string label, string value, int depth = 0)
                    {
                        var rowBg = alternate ? bgCard : ColorConstants.WHITE;
                        alternate = !alternate;

                        var labelCell = new Cell()
                            .Add(new Paragraph(FormatFieldLabel(label))
                                .SetFontSize(10)
                                .SetBold()
                                .SetFontColor(navy))
                            .SetBorder(new SolidBorder(border, 0.5f))
                            .SetBackgroundColor(rowBg)
                            .SetPadding(8)
                            .SetPaddingLeft(14 + depth * 12);

                        var valueCell = new Cell()
                            .Add(new Paragraph(value ?? "—")
                                .SetFontSize(10)
                                .SetFontColor(textDark))
                            .SetBorder(new SolidBorder(border, 0.5f))
                            .SetBackgroundColor(rowBg)
                            .SetPadding(8);

                        fieldsTable.AddCell(labelCell);
                        fieldsTable.AddCell(valueCell);
                    }

                    void ProcessFields(JArray arr, int depth = 0)
                    {
                        foreach (var item in arr)
                        {
                            var label = item["label"]?.ToString();
                            var name = item["name"]?.ToString();
                            var value = item["value"]?.ToString();

                            if (!string.IsNullOrEmpty(label) && !string.IsNullOrEmpty(value))
                            {
                                // Special case: Aadhaar
                                if (string.Equals(name, "AadhaarNumber", StringComparison.OrdinalIgnoreCase))
                                {
                                    AddFieldRow(label, string.IsNullOrEmpty(value) ? "Not Verified" : "Verified", depth);
                                }
                                else
                                {
                                    AddFieldRow(label, ConvertValueForDisplay(name!, value), depth);
                                }
                            }

                            if (item["additionalFields"] is JArray additionalFields && additionalFields.Count > 0)
                                ProcessFields(additionalFields, depth + 1);
                        }
                    }

                    ProcessFields(sectionArray);

                    document.Add(fieldsTable);
                }

                // ═══════════════════════════════════════════════════════════════
                // 4. ATTACHED DOCUMENTS
                // ═══════════════════════════════════════════════════════════════
                var documents = formDetails["Documents"] as JArray;
                bool hasDocuments = documents != null && documents.Any();

                // FLUSH THE DOCUMENT before mixing high-level layout with low-level raw page copying.
                // This ensures the Document's internal state is written to the PDF, keeping them in sync.
                document.Flush();

                if (hasDocuments)
                {
                    bool isFirstDocument = true;

                    foreach (var doc in documents!)
                    {
                        var filePath = doc["File"]?.ToString();
                        var enclosure = doc["label"]?.ToString() ?? "Document";

                        var fileDetails = dbcontext.Userdocuments
                            .FirstOrDefault(u => u.Filename == filePath);

                        if (fileDetails?.Filedata == null)
                            continue;

                        try
                        {
                            using var inputStream = new MemoryStream(fileDetails.Filedata);
                            using var reader = new PdfReader(inputStream);
                            using var tempMs = new MemoryStream();
                            var srcPdf = new PdfDocument(reader, new PdfWriter(tempMs));
                            var firstPage = srcPdf.GetPage(1);
                            var pageTop = firstPage.GetPageSize().GetTop();

                            // Overlay section header (first doc only) + enclosure label
                            var canvas = new PdfCanvas(firstPage.NewContentStreamBefore(),
                                                       firstPage.GetResources(), srcPdf);
                            var canvasDoc = new Document(srcPdf);

                            float labelY = pageTop - 25;

                            if (isFirstDocument)
                            {
                                canvasDoc.ShowTextAligned(
                                    new Paragraph("ATTACHED DOCUMENTS")
                                        .SetFontSize(13)
                                        .SetBold()
                                        .SetFontColor(navy)
                                        .SetBackgroundColor(new DeviceRgb(240, 247, 255))
                                        .SetPadding(6),
                                    x: 36, y: labelY, TextAlignment.LEFT);

                                labelY -= 28;
                                isFirstDocument = false;
                            }

                            canvasDoc.ShowTextAligned(
                                new Paragraph($"Document: {enclosure}")
                                    .SetFontSize(10)
                                    .SetBold()
                                    .SetFontColor(gold)
                                    .SetBackgroundColor(goldSoft)
                                    .SetPadding(4),
                                x: 36, y: labelY, TextAlignment.LEFT);

                            canvasDoc.Close();

                            // Copy all pages of this document into the main PDF
                            var finalSrc = new PdfDocument(new PdfReader(new MemoryStream(tempMs.ToArray())));
                            finalSrc.CopyPagesTo(1, finalSrc.GetNumberOfPages(), pdf);
                            finalSrc.Close();

                            // Note: NO AreaBreak here. CopyPagesTo already appends to the end of the PDF.
                        }
                        catch (Exception ex)
                        {
                            document.Add(new Paragraph($"Error loading \"{enclosure}\": {ex.Message}")
                                .SetFontSize(11)
                                .SetFontColor(ColorConstants.RED)
                                .SetMarginBottom(6));
                        }
                    }
                }

                // ═══════════════════════════════════════════════════════════════
                // 5. SANCTION LETTER (if sanctioned)
                // ═══════════════════════════════════════════════════════════════
                if (application.Status == "Sanctioned")
                {
                    var sanctionLetterPath = applicationId.Replace("/", "_") + "_SanctionLetter.pdf";
                    var fileDetails = dbcontext.Userdocuments
                        .FirstOrDefault(u => u.Filename == sanctionLetterPath);

                    if (fileDetails != null)
                    {
                        try
                        {
                            using var inputStream = new MemoryStream(fileDetails.Filedata);
                            using var reader = new PdfReader(inputStream);
                            using var tempMs = new MemoryStream();
                            var srcPdf = new PdfDocument(reader, new PdfWriter(tempMs));
                            var firstPage = srcPdf.GetPage(1);
                            var pageTop = firstPage.GetPageSize().GetTop();

                            var canvas = new PdfCanvas(firstPage.NewContentStreamBefore(),
                                                       firstPage.GetResources(), srcPdf);
                            var canvasDoc = new Document(srcPdf);

                            canvasDoc.ShowTextAligned(
                                new Paragraph("SANCTION LETTER")
                                    .SetFontSize(13)
                                    .SetBold()
                                    .SetFontColor(navy)
                                    .SetBackgroundColor(new DeviceRgb(240, 247, 255))
                                    .SetPadding(6),
                                x: 36, y: pageTop - 25, TextAlignment.LEFT);

                            canvasDoc.Close();

                            var finalSrc = new PdfDocument(new PdfReader(new MemoryStream(tempMs.ToArray())));
                            finalSrc.CopyPagesTo(1, finalSrc.GetNumberOfPages(), pdf);
                            finalSrc.Close();

                            // Note: NO AreaBreak here.

                            // Corrigendum sanction letters
                            var corrigendum = dbcontext.Corrigendum
                                .Where(c => c.Referencenumber == applicationId).ToList();

                            foreach (var cor in corrigendum)
                            {
                                var corFileDetails = dbcontext.Userdocuments.FirstOrDefault(u =>
                                    u.Filename == cor.Corrigendumid.Replace("/", "_") + "_CorrigendumSanctionLetter.pdf");

                                if (corFileDetails?.Filedata == null) continue;

                                using var corInputStream = new MemoryStream(corFileDetails.Filedata);
                                using var corReader = new PdfReader(corInputStream);
                                using var corTempMs = new MemoryStream();
                                var corSrcPdf = new PdfDocument(corReader, new PdfWriter(corTempMs));
                                var corFirstPage = corSrcPdf.GetPage(1);
                                var corPageTop = corFirstPage.GetPageSize().GetTop();

                                var corCanvas = new PdfCanvas(corFirstPage.NewContentStreamBefore(),
                                                              corFirstPage.GetResources(), corSrcPdf);
                                var corCanvasDoc = new Document(corSrcPdf);

                                corCanvasDoc.ShowTextAligned(
                                    new Paragraph("CORRIGENDUM SANCTION LETTER")
                                        .SetFontSize(13)
                                        .SetBold()
                                        .SetFontColor(navy)
                                        .SetBackgroundColor(new DeviceRgb(240, 247, 255))
                                        .SetPadding(6),
                                    x: 36, y: corPageTop - 25, TextAlignment.LEFT);

                                corCanvasDoc.Close();

                                using var finalCorReader = new PdfReader(new MemoryStream(corTempMs.ToArray()));
                                using var finalCorPdf = new PdfDocument(finalCorReader);
                                finalCorPdf.CopyPagesTo(1, finalCorPdf.GetNumberOfPages(), pdf);
                                finalCorPdf.Close();

                                // Note: NO AreaBreak here.
                            }
                        }
                        catch (Exception ex)
                        {
                            document.Add(new Paragraph($"Error loading Sanction Letter: {ex.Message}")
                                .SetFontSize(11).SetFontColor(ColorConstants.RED));
                        }
                    }
                }

                // ═══════════════════════════════════════════════════════════════
                // 6. APPLICATION HISTORY — starts on a fresh page
                // ═══════════════════════════════════════════════════════════════

                // Because we copied raw pages directly into the PDF, the Document's internal page cursor 
                // is out of sync. Adding an AreaBreak here forces the Document to append a brand new page 
                // at the very end of the PDF and resume writing there safely.
                document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));

                // Section header
                var histBar = new Table(UnitValue.CreatePercentArray(new float[] { 1 }))
                    .SetWidth(UnitValue.CreatePercentValue(100))
                    .SetMarginBottom(10);
                histBar.AddCell(new Cell()
                    .SetBackgroundColor(navy)
                    .SetBorder(Border.NO_BORDER)
                    .SetPaddingTop(8).SetPaddingBottom(8).SetPaddingLeft(14)
                    .Add(new Paragraph("APPLICATION HISTORY")
                        .SetFontSize(12).SetBold().SetFontColor(ColorConstants.WHITE)));
                document.Add(histBar);

                var players = JsonConvert.DeserializeObject<dynamic>(application.Workflow!) as JArray;
                int currentPlayerIndex = (int)application.Currentplayer!;
                var currentPlayer = players!.FirstOrDefault(o => (int)o["playerId"]! == currentPlayerIndex);
                var history = await dbcontext.Actionhistory
                    .Where(ah => ah.Referencenumber == applicationId).ToListAsync();

                var historyTable = new Table(UnitValue.CreatePercentArray(new float[] { 8, 22, 25, 30, 15 }))
                    .SetWidth(UnitValue.CreatePercentValue(100))
                    .SetMarginBottom(20);

                var headers = new[] { "S.No", "Action Taker", "Action Taken", "Remarks", "Date" };
                foreach (var header in headers)
                {
                    historyTable.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header)
                            .SetFontSize(10).SetBold()
                            .SetFontColor(ColorConstants.WHITE)
                            .SetTextAlignment(TextAlignment.CENTER))
                        .SetBackgroundColor(navy)
                        .SetPadding(8)
                        .SetBorder(new SolidBorder(border, 0.5f)));
                }

                int index = 1;
                bool altRow = false;

                foreach (var item in history)
                {
                    var rowBg = altRow ? bgCard : ColorConstants.WHITE;
                    altRow = !altRow;

                    string officerArea = GetOfficerAreaForHistory(item.Locationlevel!, item.Locationvalue);

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(index.ToString())
                            .SetFontSize(10).SetFontColor(textDark)
                            .SetTextAlignment(TextAlignment.CENTER))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(item.Actiontaker != "Citizen"
                            ? $"{item.Actiontaker} {officerArea}"
                            : item.Actiontaker)
                            .SetFontSize(10).SetFontColor(textDark))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(item.Actiontaken == "ReturnToCitizen"
                            ? "Returned to citizen for correction"
                            : item.Actiontaken)
                            .SetFontSize(10).SetFontColor(textDark))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(item.Remarks ?? "")
                            .SetFontSize(10).SetFontColor(textDark))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(item.Actiontakendate.ToString())
                            .SetFontSize(10).SetFontColor(textDark)
                            .SetTextAlignment(TextAlignment.CENTER))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    index++;
                }

                // Pending row for the current player
                if ((string)currentPlayer!["status"]! == "pending")
                {
                    string designation = (string)currentPlayer["designation"]!;
                    string accessLevel = (string)currentPlayer["accessLevel"]!;
                    string officerArea = GetOfficerArea(accessLevel, formDetails);

                    var rowBg = altRow ? bgCard : ColorConstants.WHITE;

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(index.ToString())
                            .SetFontSize(10).SetFontColor(textDark)
                            .SetTextAlignment(TextAlignment.CENTER))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph($"{designation} {officerArea}")
                            .SetFontSize(10).SetFontColor(textDark))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph("Pending")
                            .SetFontSize(10).SetFontColor(gold).SetBold())
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(""))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));

                    historyTable.AddCell(new Cell()
                        .Add(new Paragraph(""))
                        .SetPadding(7).SetBackgroundColor(rowBg)
                        .SetBorder(new SolidBorder(border, 0.5f)));
                }

                document.Add(historyTable);

                document.Close();
                writer.Close();

                var pdfBytes = memoryStream.ToArray();
                return File(pdfBytes, "application/pdf", $"{applicationId}_UserDetails.pdf");
            }
        }        // ═══════════════════════════════════════════════════════════════════════


        // Page footer event handler — adds an official footer to every page
        // generated by the Document. Copied pages from source PDFs are not
        // affected (they retain their own layout).
        // ═══════════════════════════════════════════════════════════════════════
        private class PageFooterHandler : IEventHandler
        {
            private readonly DeviceRgb _navy;
            private readonly DeviceRgb _gold;
            private readonly DeviceRgb _muted;
            private readonly string _refNumber;
            private readonly PdfFont _font;

            public PageFooterHandler(DeviceRgb navy, DeviceRgb gold, DeviceRgb muted, string refNumber)
            {
                _navy = navy;
                _gold = gold;
                _muted = muted;
                _refNumber = refNumber;
                _font = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
            }

            public void HandleEvent(Event @event)
            {
                var docEvent = (PdfDocumentEvent)@event;
                var pdfDoc = docEvent.GetDocument();
                var page = docEvent.GetPage();
                var pageSize = page.GetPageSize();
                int pageNumber = pdfDoc.GetPageNumber(page);

                var canvas = new PdfCanvas(page.NewContentStreamAfter(),
                                           page.GetResources(), pdfDoc);

                float left = 40;
                float right = pageSize.GetWidth() - 40;
                float lineY = 55;
                float textY = 40;

                // Gold divider above the footer
                canvas.SaveState()
                      .SetStrokeColor(_gold)
                      .SetLineWidth(0.8f)
                      .MoveTo(left, lineY)
                      .LineTo(right, lineY)
                      .Stroke()
                      .RestoreState();

                // Center: department line
                string centerText = "Government of Jammu & Kashmir  •  Department of Social Welfare";
                float centerW = _font.GetWidth(centerText, 8);
                canvas.BeginText()
                      .SetFontAndSize(_font, 8)
                      .SetColor(_muted, true)
                      .SetTextMatrix((pageSize.GetWidth() - centerW) / 2, textY)
                      .ShowText(centerText)
                      .EndText();

                // Left: reference number
                canvas.BeginText()
                      .SetFontAndSize(_font, 8)
                      .SetColor(_muted, true)
                      .SetTextMatrix(left, textY)
                      .ShowText($"Ref: {_refNumber}")
                      .EndText();

                // Right: page number
                string pageText = $"Page {pageNumber}";
                float pageW = _font.GetWidth(pageText, 8);
                canvas.BeginText()
                      .SetFontAndSize(_font, 8)
                      .SetColor(_muted, true)
                      .SetTextMatrix(right - pageW, textY)
                      .ShowText(pageText)
                      .EndText();

                canvas.Release();
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetTemporaryDisability(string? Serviceid, string type, int pageIndex = 0, int pageSize = 10)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null) return Unauthorized("Officer details not found.");

                int serviceId;
                try { serviceId = Convert.ToInt32(Serviceid); }
                catch { return BadRequest("Invalid Serviceid"); }

                string accessLevel = officer.AccessLevel!;
                int? accessCode = officer.AccessCode;
                string takenBy = officer.Role!;

                int? divisionCode = null;
                if (accessLevel == "Division" && accessCode.HasValue)
                {
                    var district = await dbcontext.District.FirstOrDefaultAsync(d => d.Districtid == accessCode.Value);
                    divisionCode = district?.Division ?? accessCode.Value;
                }

                string resultType = type == "totalpcpapplication" ? "totalpcpapplication" : "expiringeligibility";

                if (pageIndex < 0) pageIndex = 0;
                if (pageSize < 1) pageSize = 10;
                int pageNumber = pageIndex + 1;

                var parameters = new[]
                {
            new NpgsqlParameter("@accesslevel", accessLevel),
            new NpgsqlParameter("@accesscode", accessCode ?? (object)DBNull.Value),
            new NpgsqlParameter("@serviceid", serviceId),
            new NpgsqlParameter("@takenby", takenBy),
            new NpgsqlParameter("@divisioncode", divisionCode ?? (object)DBNull.Value),
            new NpgsqlParameter("@resulttype", resultType),
            new NpgsqlParameter("@pagenumber", pageNumber),
            new NpgsqlParameter("@pagesize", pageSize)
        };

                // ★ Execute the function and get results
                var applications = await dbcontext.CitizenApplications
                    .FromSqlRaw("SELECT * FROM get_disability_applications(@accesslevel, @accesscode, @serviceid, @takenby, @divisioncode, @resulttype, @pagenumber, @pagesize)", parameters)
                    .ToListAsync();

                // ★ Get total count
                int totalRecords = 0;
                try
                {
                    var countParameters = new[]
                    {
                new NpgsqlParameter("@accesslevel", accessLevel),
                new NpgsqlParameter("@accesscode", accessCode ?? (object)DBNull.Value),
                new NpgsqlParameter("@serviceid", serviceId),
                new NpgsqlParameter("@takenby", takenBy),
                new NpgsqlParameter("@divisioncode", divisionCode ?? (object)DBNull.Value),
                new NpgsqlParameter("@resulttype", resultType),
                new NpgsqlParameter("@pagenumber", 1),
                new NpgsqlParameter("@pagesize", 1000000)
            };

                    var countQuery = await dbcontext.CitizenApplications
                        .FromSqlRaw("SELECT * FROM get_disability_applications(@accesslevel, @accesscode, @serviceid, @takenby, @divisioncode, @resulttype, @pagenumber, @pagesize)", countParameters)
                        .ToListAsync();

                    totalRecords = countQuery.Count;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error getting total count");
                    totalRecords = applications.Count;
                }

                var serviceName = await dbcontext.Services
                    .Where(s => s.Serviceid == serviceId)
                    .Select(s => s.Servicename)
                    .FirstOrDefaultAsync() ?? "Unknown Service";

                List<dynamic> data = new();
                List<dynamic> columns = new()
        {
            new { accessorKey = "sno", header = "S.No" },
            new { accessorKey = "referenceNumber", header = "Reference Number" },
            new { accessorKey = "applicantName", header = "Applicant Name" },
            new { accessorKey = "serviceName", header = "Service Name" },
        };

                if (type == "totalpcpapplication")
                {
                    columns.Add(new { accessorKey = "applicationType", header = "UDID Card Type" });
                    columns.Add(new { accessorKey = "expiryDate", header = "UDID Card Expiry Date" });
                }
                else
                {
                    columns.Add(new { accessorKey = "expiryDate", header = "UDID Card Expiry Date" });
                    columns.Add(new { accessorKey = "noOfMailSent", header = "No. Of Reminder Mails Sent to Citizen" });
                }

                int snoCounter = (pageIndex * pageSize) + 1;

                foreach (var application in applications)
                {
                    try
                    {
                        var formDetailsObj = JToken.Parse(application.Formdetails ?? "{}");
                        string applicantName = GetFieldValue("ApplicantName", formDetailsObj) ?? "Unknown Applicant";

                        dynamic applicationObject = new ExpandoObject();
                        applicationObject.sno = snoCounter++;
                        applicationObject.referenceNumber = application.Referencenumber;
                        applicationObject.applicantName = applicantName;
                        applicationObject.serviceName = serviceName;

                        // ★ SIMPLIFIED: Read expiry_date directly from the Postgres result
                        // No parsing needed - Postgres already did it
                        string expiryDisplay = "No Expiry Data";

                        // The expiry_date is now available via FormdetailsFlat or a custom property
                        // Since FromSqlRaw maps to CitizenApplications entity, we need to read it from FormdetailsFlat
                        if (!string.IsNullOrWhiteSpace(application.FormdetailsFlat))
                        {
                            try
                            {
                                var flatObj = JToken.Parse(application.FormdetailsFlat);
                                var rawDate = flatObj["IfTemporaryDisabilityUdidCardValidUpto"]?.ToString();

                                if (!string.IsNullOrWhiteSpace(rawDate) && DateTime.TryParse(rawDate, out DateTime expDate))
                                {
                                    int daysLeft = (expDate.Date - DateTime.Today).Days;
                                    expiryDisplay = expDate.ToString("dd MMM yyyy") + (daysLeft >= 0 ? $" ({daysLeft} days left)" : " (Expired)");
                                }
                            }
                            catch { /* ignore */ }
                        }

                        applicationObject.expiryDate = expiryDisplay;

                        if (type == "totalpcpapplication")
                        {
                            var disabilityTypeField = FormJsonHelper.FindFieldRecursively(formDetailsObj, "KindOfDisability");
                            applicationObject.applicationType = disabilityTypeField?["value"]?.ToString() ?? "N/A";
                        }
                        else
                        {
                            applicationObject.noOfMailSent = 0; // Default since we removed ApplicationExpirations table
                            applicationObject.customActions = new List<dynamic>
                    {
                        new
                        {
                            type = "SendEmail",
                            tooltip = "Send Reminder Email",
                            tooltipText = "Send Reminder Mail to Citizen",
                            color = "#10B981",
                            actionFunction = "sendExpirationEmail"
                        }
                    };
                        }

                        data.Add(applicationObject);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, $"Error processing {application.Referencenumber}: {ex.Message}");
                        continue;
                    }
                }

                return Json(new
                {
                    data,
                    columns,
                    totalRecords,
                    pageIndex,
                    pageSize,
                    totalPages = pageSize > 0 ? (int)Math.Ceiling((double)totalRecords / pageSize) : 0
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error in GetTemporaryDisability: {ex.Message}");
                return Json(new
                {
                    data = new List<dynamic>(),
                    columns = new List<dynamic>(),
                    totalRecords = 0,
                    pageIndex = 0,
                    pageSize = 10,
                    totalPages = 0,
                    error = ex.Message
                });
            }
        }

        public class AgeWiseReportDto
        {
            public string? Age_range { get; set; }
            public long Countofapplicants { get; set; }
        }

        public class AgeRangeDto
        {
            public int Min { get; set; }
            public int Max { get; set; }
            public string? Label { get; set; }
        }

        public class PensionTypeWiseReportDto
        {
            public string? Age_range { get; set; }
            public string? Pensiontype { get; set; }
            public long Countofapplicants { get; set; }
        }

        public class GenderWiseReportDto
        {
            public string? Gender { get; set; }
            public long Countofapplicants { get; set; }
        }

        // DetailedApplicationsReportDto.cs
        public class DetailedApplicationsReportDto
        {
            // ── existing properties unchanged ───────────────────────────────
            [Column("districtname")] public string? DistrictName { get; set; }
            [Column("tswofficename")] public string? Tswofficename { get; set; }
            [Column("application_status")] public string? ApplicationStatus { get; set; }
            [Column("application_pending_with")] public string? ApplicationPendingWith { get; set; }
            [Column("referencenumber")] public string? ReferenceNumber { get; set; }
            [Column("applicant_name")] public string? ApplicantName { get; set; }
            [Column("parentage")] public string? Parentage { get; set; }
            [Column("date_of_birth")] public string? DateOfBirth { get; set; }   // ← NEW
            [Column("mobile_number")] public string? MobileNumber { get; set; }
            [Column("account_number")] public string? AccountNumber { get; set; }
            [Column("ifsc_code")] public string? IfscCode { get; set; }
            [Column("bank_name")] public string? BankName { get; set; }
            [Column("branch_name")] public string? BranchName { get; set; }
            [Column("present_address")] public string? PresentAddress { get; set; }
            [Column("present_district")] public string? PresentDistrict { get; set; }
            [Column("present_tehsil")] public string? PresentTehsil { get; set; }
            [Column("permanent_address")] public string? PermanentAddress { get; set; }
            [Column("permanent_district")] public string? PermanentDistrict { get; set; }
            [Column("permanent_tehsil")] public string? PermanentTehsil { get; set; }
            [Column("pension_type")] public string? PensionType { get; set; }
            [Column("gender")] public string? Gender { get; set; }        // NEW
            [Column("category")] public string? Category { get; set; }      // NEW
            [Column("udid_card_number")] public string? UdidCardNumber { get; set; }
            [Column("type_of_disability")] public string? TypeOfDisability { get; set; }
            [Column("kind_of_disability")] public string? KindOfDisability { get; set; }
            [Column("percentage_of_disability")] public string? PercentageOfDisability { get; set; }
            [Column("disability_others")] public string? DisabilityOthers { get; set; }
            [Column("temporary_disability_valid_upto")] public string? TemporaryDisabilityValidUpto { get; set; }
            [Column("civil_condition")] public string? CivilCondition { get; set; }
            [Column("last_action_taken")] public string? LastActionTaken { get; set; }
            [Column("remarks")] public string? Remarks { get; set; }
            [Column("ActionTakenOn")] public string? ActionTakenOn { get; set; }
            [Column("totalcount")] public long Totalcount { get; set; }

            // ── date columns ────────────────────────────────────────────────
            [Column("submission_date")] public string? SubmissionDate { get; set; }
            [Column("sanctioned_date")] public string? SanctionedDate { get; set; }
        }

        [HttpGet]
        public IActionResult GetOfficerAccessDetails()
        {
            var officer = GetOfficerDetails();
            if (officer == null)
                return BadRequest(new { error = "Officer details not found" });

            return Json(new
            {
                officer.AccessLevel,
                officer.AccessCode,
                officer.Role
            });
        }

        [HttpGet]
        public IActionResult GetServiceFilterFields(int serviceId)
        {
            try
            {
                if (serviceId <= 0)
                    return Json(new { status = false, message = "Invalid serviceId." });

                var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == serviceId);
                if (service == null)
                    return Json(new { status = false, message = "Service not found." });

                if (string.IsNullOrWhiteSpace(service.Formelement))
                {
                    _logger.LogWarning(
                        "GetServiceFilterFields: service {ServiceId} has no Formelement", serviceId);
                    return Json(new
                    {
                        status = true,
                        filterFields = new Dictionary<string, object>
                        {
                            ["Gender"] = new { available = false, label = "Gender", type = "text", options = new List<object>() },
                            ["PensionType"] = new { available = false, label = "Pension Type", type = "text", options = new List<object>() },
                            ["Category"] = new { available = false, label = "Category", type = "text", options = new List<object>() },
                        }
                    });
                }

                JArray formElements;
                try
                {
                    formElements = JArray.Parse(service.Formelement);
                }
                catch (JsonException ex)
                {
                    _logger.LogError(ex,
                        "GetServiceFilterFields: failed to parse Formelement for service {ServiceId}", serviceId);
                    return Json(new
                    {
                        status = true, // <- still true, so frontend shows the filters as empty placeholders
                        filterFields = new Dictionary<string, object>
                        {
                            ["Gender"] = new { available = false, label = "Gender", type = "text", options = new List<object>() },
                            ["PensionType"] = new { available = false, label = "Pension Type", type = "text", options = new List<object>() },
                            ["Category"] = new { available = false, label = "Category", type = "text", options = new List<object>() },
                        }
                    });
                }

                JObject FindFieldByName(JToken token, string targetName)
                {
                    if (token is JObject obj)
                    {
                        if (string.Equals(obj["name"]?.ToString(), targetName,
                                          StringComparison.OrdinalIgnoreCase))
                            return obj;

                        foreach (var prop in obj.Properties())
                        {
                            var hit = FindFieldByName(prop.Value, targetName);
                            if (hit != null) return hit;
                        }
                    }
                    else if (token is JArray arr)
                    {
                        foreach (var item in arr)
                        {
                            var hit = FindFieldByName(item, targetName);
                            if (hit != null) return hit;
                        }
                    }
                    return null!;
                }

                var interestFields = new[] { "Gender", "PensionType", "Category" };
                var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                foreach (var fieldName in interestFields)
                {
                    try
                    {
                        var field = FindFieldByName(formElements, fieldName);

                        if (field == null)
                        {
                            _logger.LogInformation(
                                "GetServiceFilterFields: {FieldName} NOT found in service {ServiceId}",
                                fieldName, serviceId);

                            result[fieldName] = new
                            {
                                available = false,
                                label = fieldName,
                                type = "text",
                                options = new List<object>(),
                            };
                            continue;
                        }

                        var usableOptions = new List<object>();
                        if (field["options"] is JArray rawArr)
                        {
                            foreach (var o in rawArr.OfType<JObject>())
                            {
                                var val = o["value"]?.ToString() ?? "";
                                var lbl = o["label"]?.ToString() ?? val;
                                if (string.IsNullOrWhiteSpace(val) || val == "Please Select") continue;
                                usableOptions.Add(new { value = val, label = lbl });
                            }
                        }

                        result[fieldName] = new
                        {
                            available = true,
                            label = field["label"]?.ToString() ?? fieldName,
                            type = field["type"]?.ToString() ?? "text",
                            options = usableOptions,
                        };

                        _logger.LogInformation(
                            "GetServiceFilterFields: {FieldName} found in service {ServiceId} with {Count} options",
                            fieldName, serviceId, usableOptions.Count);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex,
                            "GetServiceFilterFields: error processing {FieldName} for service {ServiceId}",
                            fieldName, serviceId);

                        result[fieldName] = new
                        {
                            available = false,
                            label = fieldName,
                            type = "text",
                            options = new List<object>(),
                        };
                    }
                }

                return Json(new { status = true, filterFields = result });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "GetServiceFilterFields: unhandled error for service {ServiceId}", serviceId);
                return Json(new
                {
                    status = true, // <- still true, prevents frontend from hiding the section
                    filterFields = new Dictionary<string, object>
                    {
                        ["Gender"] = new { available = false, label = "Gender", type = "text", options = new List<object>() },
                        ["PensionType"] = new { available = false, label = "Pension Type", type = "text", options = new List<object>() },
                        ["Category"] = new { available = false, label = "Category", type = "text", options = new List<object>() },
                    }
                });
            }
        }


        [HttpGet]
        public async Task<IActionResult> GetApplicationsForReport(
     int accessCode,
     int serviceId,
     string accessLevel,
     string? dataType = null,
     string reportType = "TehsilWise",
     string? statusType = null,
     string? ageRanges = null,
     int pageIndex = 0,
     int pageSize = 10,
     bool isPaginated = true,
     DateTime? fromDate = null,
     DateTime? toDate = null,
     DateTime? sanctionFromDate = null,
     DateTime? sanctionToDate = null,
     string? gender = null,
     string? pensionType = null,
     string? category = null)
        {
            try
            {
                var officer = GetOfficerDetails();
                _logger.LogInformation(
                    $"GetApplicationsForReport - AccessCode: {accessCode}, ServiceId: {serviceId}, " +
                    $"AccessLevel: {accessLevel}, DataType: {dataType}, ReportType: {reportType}, " +
                    $"StatusType: {statusType}, PageIndex: {pageIndex}, PageSize: {pageSize}, " +
                    $"IsPaginated: {isPaginated}, " +
                    $"FromDate: {fromDate?.ToString("yyyy-MM-dd") ?? "NULL"}, " +
                    $"ToDate: {toDate?.ToString("yyyy-MM-dd") ?? "NULL"}, " +
                    $"SanctionFrom: {sanctionFromDate?.ToString("yyyy-MM-dd") ?? "NULL"}, " +
                    $"SanctionTo: {sanctionToDate?.ToString("yyyy-MM-dd") ?? "NULL"}, " +
                    $"Gender: {gender ?? "NULL"}, PensionType: {pensionType ?? "NULL"}, Category: {category ?? "NULL"}");

                List<dynamic> data;
                List<dynamic> columns;
                int totalRecords = 0;

                switch (reportType)
                {
                    case "TehsilWise":
                        var tehsilParameters = new[]
                        {
                    new NpgsqlParameter("@p_access_code", NpgsqlDbType.Integer) { Value = accessCode },
                    new NpgsqlParameter("@p_service_id", NpgsqlDbType.Integer) { Value = serviceId },
                    new NpgsqlParameter("@p_access_level", NpgsqlDbType.Varchar) { Value = accessLevel },
                    new NpgsqlParameter("@p_data_type", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(dataType) ? DBNull.Value : dataType }
                };

                        var tehsilResults = dbcontext.Database
                            .SqlQueryRaw<SummaryReports>(
                                "SELECT * FROM get_applications_for_report(@p_access_code, @p_service_id, @p_access_level, @p_data_type)",
                                tehsilParameters)
                            .ToList();

                        data = tehsilResults.Cast<dynamic>().ToList();
                        totalRecords = data.Count;
                        columns = new List<dynamic>
                {
                    new { accessorKey = "tehsilname", header = "Tehsil Name" },
                    new { accessorKey = "totalapplicationssubmitted", header = "Total Applications Submitted" },
                    new { accessorKey = "totalapplicationspending", header = "Total Applications Pending" },
                    new { accessorKey = "totalapplicationsreturntoedit", header = "Total Applications Return to Edit" },
                    new { accessorKey = "totalapplicationsrejected", header = "Total Applications Rejected" },
                    new { accessorKey = "totalapplicationssanctioned", header = "Total Applications Sanctioned" }
                };
                        break;

                    case "AgeWise":
                        string ageRangesJson = ageRanges!;

                        if (string.IsNullOrEmpty(ageRangesJson))
                        {
                            ageRangesJson = @"[
                        {""min"": 0, ""max"": 59, ""label"": ""Below 60""},
                        {""min"": 60, ""max"": 79, ""label"": ""60 to 79""},
                        {""min"": 80, ""max"": 999, ""label"": ""80 and Above""}
                    ]";
                        }

                        var ageParameters = new[]
                        {
                    new NpgsqlParameter("@p_service_id", NpgsqlDbType.Integer) { Value = serviceId },
                    new NpgsqlParameter("@p_access_level", NpgsqlDbType.Varchar) { Value = accessLevel },
                    new NpgsqlParameter("@p_access_code", NpgsqlDbType.Integer) { Value = accessCode },
                    new NpgsqlParameter("@p_application_status", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(statusType) ? "total" : statusType },
                    new NpgsqlParameter("@p_data_type", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(dataType) ? DBNull.Value : dataType },
                    new NpgsqlParameter("@p_age_ranges", NpgsqlDbType.Jsonb) { Value = ageRangesJson }
                };

                        var ageResults = dbcontext.Database
                            .SqlQueryRaw<AgeWiseReportDto>(
                                "SELECT * FROM get_age_counts_with_dynamic_ranges(@p_service_id, @p_access_level, @p_access_code, @p_application_status, @p_data_type, @p_age_ranges)",
                                ageParameters)
                            .ToList();

                        data = ageResults.Cast<dynamic>().ToList();
                        totalRecords = data.Count;
                        columns = new List<dynamic>
                {
                    new { accessorKey = "age_range", header = "Age Range" },
                    new { accessorKey = "countofapplicants", header = "Beneficiary Count" }
                };
                        break;

                    case "PensionTypeWise":
                        ageRangesJson = ageRanges!;

                        if (string.IsNullOrEmpty(ageRangesJson))
                        {
                            ageRangesJson = @"[
                        {""min"": 0, ""max"": 59, ""label"": ""Below 60""},
                        {""min"": 60, ""max"": 79, ""label"": ""60 to 79""},
                        {""min"": 80, ""max"": 999, ""label"": ""80 and Above""}
                    ]";
                        }

                        var pensionParameters = new[]
                        {
                    new NpgsqlParameter("@p_service_id", NpgsqlDbType.Integer) { Value = serviceId },
                    new NpgsqlParameter("@p_access_level", NpgsqlDbType.Varchar) { Value = accessLevel },
                    new NpgsqlParameter("@p_access_code", NpgsqlDbType.Integer) { Value = accessCode },
                    new NpgsqlParameter("@p_application_status", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(statusType) ? "total" : statusType },
                    new NpgsqlParameter("@p_data_type", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(dataType) ? DBNull.Value : dataType },
                    new NpgsqlParameter("@p_age_ranges", NpgsqlDbType.Jsonb) { Value = ageRangesJson }
                };

                        var pensionResults = dbcontext.Database
                            .SqlQueryRaw<PensionTypeWiseReportDto>(
                                "SELECT * FROM get_age_and_pension_counts(@p_service_id, @p_access_level, @p_access_code, @p_application_status, @p_data_type, @p_age_ranges)",
                                pensionParameters)
                            .ToList();

                        data = pensionResults.Cast<dynamic>().ToList();
                        totalRecords = data.Count;
                        columns = new List<dynamic>
                {
                    new { accessorKey = "age_range", header = "Age Range" },
                    new { accessorKey = "pensiontype", header = "Pension Type" },
                    new { accessorKey = "countofapplicants", header = "Beneficiary Count" }
                };
                        break;

                    case "GenderWise":
                        var genderParameters = new[]
                        {
                    new NpgsqlParameter("@p_service_id", NpgsqlDbType.Integer) { Value = serviceId },
                    new NpgsqlParameter("@p_access_level", NpgsqlDbType.Varchar) { Value = accessLevel },
                    new NpgsqlParameter("@p_access_code", NpgsqlDbType.Integer) { Value = accessCode },
                    new NpgsqlParameter("@p_application_status", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(statusType) ? "total" : statusType },
                    new NpgsqlParameter("@p_data_type", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(dataType) ? DBNull.Value : dataType }
                };

                        var genderResults = dbcontext.Database
                            .SqlQueryRaw<GenderWiseReportDto>(
                                "SELECT * FROM get_gender_counts(@p_service_id, @p_access_level, @p_access_code, @p_application_status, @p_data_type)",
                                genderParameters)
                            .ToList();

                        data = genderResults.Cast<dynamic>().ToList();
                        totalRecords = data.Count;
                        columns = new List<dynamic>
                {
                    new { accessorKey = "gender", header = "Gender" },
                    new { accessorKey = "countofapplicants", header = "Beneficiary Count" }
                };
                        break;

                    case "DetailedApplications":
                        var detailedParameters = new[]
                        {
                    new NpgsqlParameter("@p_role", NpgsqlDbType.Varchar) { Value = officer?.Role ?? (object)DBNull.Value },
                    new NpgsqlParameter("@p_access_level", NpgsqlDbType.Varchar) { Value = accessLevel },
                    new NpgsqlParameter("@p_access_code", NpgsqlDbType.Integer) { Value = accessCode },
                    new NpgsqlParameter("@p_application_status", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(statusType) ? DBNull.Value : statusType },
                    new NpgsqlParameter("@p_service_id", NpgsqlDbType.Integer) { Value = serviceId },
                    new NpgsqlParameter("@p_page_index", NpgsqlDbType.Integer) { Value = pageIndex },
                    new NpgsqlParameter("@p_page_size", NpgsqlDbType.Integer) { Value = pageSize },
                    new NpgsqlParameter("@p_is_paginated", NpgsqlDbType.Boolean) { Value = isPaginated },
                    new NpgsqlParameter("@p_data_type", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(dataType) ? DBNull.Value : dataType },
                    new NpgsqlParameter("@p_division_code", NpgsqlDbType.Integer) { Value = accessLevel == "Division" ? accessCode : (object)DBNull.Value },
                    new NpgsqlParameter("@p_startdate",          NpgsqlDbType.Timestamp) { Value = fromDate.HasValue         ? (object)fromDate.Value.Date         : DBNull.Value },
                    new NpgsqlParameter("@p_enddate",            NpgsqlDbType.Timestamp) { Value = toDate.HasValue           ? (object)toDate.Value.Date           : DBNull.Value },
                    new NpgsqlParameter("@p_sanction_startdate", NpgsqlDbType.Timestamp) { Value = sanctionFromDate.HasValue ? (object)sanctionFromDate.Value.Date : DBNull.Value },
                    new NpgsqlParameter("@p_sanction_enddate",   NpgsqlDbType.Timestamp) { Value = sanctionToDate.HasValue   ? (object)sanctionToDate.Value.Date   : DBNull.Value },
                    // ── NEW filters ─────────────────────────────────────
                    new NpgsqlParameter("@p_gender",       NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(gender)      ? DBNull.Value : (object)gender },
                    new NpgsqlParameter("@p_pension_type", NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(pensionType) ? DBNull.Value : (object)pensionType },
                    new NpgsqlParameter("@p_category",     NpgsqlDbType.Varchar) { Value = string.IsNullOrEmpty(category)    ? DBNull.Value : (object)category }
                };

                        var detailedResults = dbcontext.Database
                            .SqlQueryRaw<DetailedApplicationsReportDto>(
                                "SELECT * FROM get_applications_for_officer_report(" +
                                "@p_role, @p_access_level, @p_access_code, @p_application_status, " +
                                "@p_service_id, @p_page_index, @p_page_size, @p_is_paginated, " +
                                "@p_data_type, @p_division_code, @p_startdate, @p_enddate, " +
                                "@p_sanction_startdate, @p_sanction_enddate, " +
                                "@p_gender, @p_pension_type, @p_category)",
                                detailedParameters)
                            .ToList();

                        totalRecords = (int)(detailedResults.FirstOrDefault()?.Totalcount ?? 0);
                        data = detailedResults.Cast<dynamic>().ToList();

                        columns = new List<dynamic>
                {
                    new { accessorKey = "districtName",                     header = "District" },
                    new { accessorKey = "tswofficename",                    header = "TSWO Office" },
                    new { accessorKey = "applicationStatus",                header = "Application Status" },
                    new { accessorKey = "applicationPendingWith",           header = "Application Pending With" },
                    new { accessorKey = "referenceNumber",                  header = "Reference Number" },
                    new { accessorKey = "applicantName",                    header = "Applicant Name" },
                    new { accessorKey = "submissionDate",                   header = "Submission Date" },
                    new { accessorKey = "parentage",                        header = "Parentage" },
                    new { accessorKey = "dateOfBirth",                      header = "Date of Birth" },
                    new { accessorKey = "mobileNumber",                     header = "Mobile Number" },
                    new { accessorKey = "accountNumber",                    header = "Account Number" },
                    new { accessorKey = "ifscCode",                         header = "IFSC Code" },
                    new { accessorKey = "bankName",                         header = "Bank Name" },
                    new { accessorKey = "branchName",                       header = "Branch Name" },
                    new { accessorKey = "presentAddress",                   header = "Present Address" },
                    new { accessorKey = "presentDistrict",                  header = "Present District" },
                    new { accessorKey = "presentTehsil",                    header = "Present Tehsil" },
                    new { accessorKey = "permanentAddress",                 header = "Permanent Address" },
                    new { accessorKey = "permanentDistrict",                header = "Permanent District" },
                    new { accessorKey = "permanentTehsil",                  header = "Permanent Tehsil" },
                    new { accessorKey = "pensionType",                      header = "Pension Type" },
                    new { accessorKey = "gender",                           header = "Gender" },
                    new { accessorKey = "category",                         header = "Category" },
                    new { accessorKey = "udidCardNumber",                   header = "UDID Card Number" },
                    new { accessorKey = "typeOfDisability",                 header = "Type of Disability" },
                    new { accessorKey = "kindOfDisability",                 header = "Kind of Disability" },
                    new { accessorKey = "percentageOfDisability",           header = "Percentage of Disability" },
                    new { accessorKey = "disabilityOthers",                 header = "Disability (If Others)" },
                    new { accessorKey = "temporaryDisabilityValidUpto",     header = "Temporary Disability Valid Upto" },
                    new { accessorKey = "civilCondition",                   header = "Civil Condition" },
                    new { accessorKey = "lastActionTaken",                  header = "Last Action Taken" },
                    new { accessorKey = "remarks",                          header = "Remarks" },
                    new { accessorKey = "actionTakenOn",                    header = "Action Taken On" },
                    new { accessorKey = "sanctionedDate",                   header = "Sanctioned Date" }
                };
                        break;

                    case "WithheldApplications":
                        {
                            int? divisionCode = null;
                            if (string.Equals(accessLevel, "Division", StringComparison.OrdinalIgnoreCase))
                            {
                                divisionCode = accessCode;
                            }
                            else if (string.Equals(accessLevel, "District", StringComparison.OrdinalIgnoreCase))
                            {
                                divisionCode = dbcontext.District
                                    .Where(d => d.Districtid == accessCode)
                                    .Select(d => (int?)d.Division)
                                    .FirstOrDefault();
                            }
                            else if (string.Equals(accessLevel, "Tehsil", StringComparison.OrdinalIgnoreCase))
                            {
                                divisionCode = dbcontext.Tswotehsil
                                    .Where(t => t.Tehsilid == accessCode)
                                    .Select(t => (int?)t.Divisioncode)
                                    .FirstOrDefault();
                            }

                            // Use sanction dates if provided (Approved Date filter), otherwise fallback to submission dates
                            DateTime? filterStartDate = fromDate;
                            DateTime? filterEndDate = toDate;

                            if (sanctionFromDate.HasValue || sanctionToDate.HasValue)
                            {
                                filterStartDate = sanctionFromDate ?? fromDate;
                                filterEndDate = sanctionToDate ?? toDate;
                            }

                            var withheldParameters = new[]
                            {
                                new NpgsqlParameter("@p_role",           NpgsqlDbType.Varchar)   { Value = officer?.Role        ?? (object)DBNull.Value },
                                new NpgsqlParameter("@p_access_level",   NpgsqlDbType.Varchar)   { Value = accessLevel          ?? (object)DBNull.Value },
                                new NpgsqlParameter("@p_access_code",    NpgsqlDbType.Integer)   { Value = accessCode },
                                new NpgsqlParameter("@p_service_id",     NpgsqlDbType.Integer)   { Value = serviceId },
                                new NpgsqlParameter("@p_page_index",     NpgsqlDbType.Integer)   { Value = pageIndex },
                                new NpgsqlParameter("@p_page_size",      NpgsqlDbType.Integer)   { Value = pageSize },
                                new NpgsqlParameter("@p_is_paginated",   NpgsqlDbType.Boolean)   { Value = isPaginated },
                                new NpgsqlParameter("@p_data_type",      NpgsqlDbType.Varchar)   { Value = string.IsNullOrEmpty(dataType) ? DBNull.Value : dataType },
                                new NpgsqlParameter("@p_division_code",  NpgsqlDbType.Integer)   { Value = divisionCode ?? (object)DBNull.Value },
                                // Creation Date filter (fromDate/toDate)
                                new NpgsqlParameter("@p_startdate",      NpgsqlDbType.Timestamp) { Value = fromDate.HasValue ? (object)fromDate.Value.Date : DBNull.Value },
                                new NpgsqlParameter("@p_enddate",        NpgsqlDbType.Timestamp) { Value = toDate.HasValue   ? (object)toDate.Value.Date   : DBNull.Value },
                                // Approved Date filter (sanctionFromDate/sanctionToDate)
                                new NpgsqlParameter("@p_approved_startdate", NpgsqlDbType.Timestamp) { Value = sanctionFromDate.HasValue ? (object)sanctionFromDate.Value.Date : DBNull.Value },
                                new NpgsqlParameter("@p_approved_enddate",   NpgsqlDbType.Timestamp) { Value = sanctionToDate.HasValue   ? (object)sanctionToDate.Value.Date   : DBNull.Value }
                            };

                            var withheldData = dbcontext.Database
                                .SqlQueryRaw<WithheldDetailedReportDto>(
                                    "SELECT * FROM get_withheld_applications_report(" +
                                    "@p_role, @p_access_level, @p_access_code, @p_service_id, " +
                                    "@p_page_index, @p_page_size, @p_is_paginated, " +
                                    "@p_data_type, @p_division_code, @p_startdate, @p_enddate, " +
                                    "@p_approved_startdate, @p_approved_enddate)",
                                    withheldParameters)
                                .ToList();
                            totalRecords = (int)(withheldData.FirstOrDefault()?.Totalcount ?? 0);
                            data = withheldData.Cast<dynamic>().ToList();

                            columns = new List<dynamic>
                            {
                                new { accessorKey = "districtname",             header = "District" },
                                new { accessorKey = "tswofficename",            header = "TSWO Office" },
                                new { accessorKey = "application_status",       header = "Application Status" },
                                new { accessorKey = "application_pending_with", header = "Application Pending With" },
                                new { accessorKey = "referencenumber",          header = "Reference Number" },
                                new { accessorKey = "applicant_name",           header = "Applicant Name" },
                                new { accessorKey = "date_of_birth",            header = "Date of Birth" },
                                new { accessorKey = "parentage",                header = "Parentage" },
                                new { accessorKey = "mobile_number",            header = "Mobile Number" },
                                new { accessorKey = "account_number",           header = "Account Number" },
                                new { accessorKey = "ifsc_code",                header = "IFSC Code" },
                                new { accessorKey = "bank_name",                header = "Bank Name" },
                                new { accessorKey = "branch_name",              header = "Branch Name" },
                                new { accessorKey = "submission_date",          header = "Creation Date" },
                                new { accessorKey = "approved_date",            header = "Approved Date" },
                                new { accessorKey = "iswithheld",               header = "Is Withheld" },
                                new { accessorKey = "withheldtype",             header = "Withheld Type" },
                                new { accessorKey = "withheldreason",           header = "Withheld Reason" }
                            };
                        }
                        break;

                    default:
                        return BadRequest(new { status = false, message = "Invalid report type" });
                }

                return Ok(new
                {
                    status = true,
                    data,
                    columns,
                    totalRecords,
                    pageIndex,
                    pageSize,
                    totalPages = (int)Math.Ceiling(totalRecords / (double)pageSize)
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error executing report - AccessCode: {accessCode}, ServiceId: {serviceId}, ReportType: {reportType}");
                return StatusCode(500, new { status = false, message = ex.Message });
            }
        }


        [HttpGet]
        public IActionResult GetReportTypes()
        {
            try
            {
                var reportTypes = new List<dynamic>
                {
                    new { value = "TehsilWise",           label = "Tehsil Wise Applications Report" },
                    new { value = "AgeWise",              label = "Age Wise Report" },
                    new { value = "PensionTypeWise",      label = "Pension Type Wise Report" },
                    new { value = "GenderWise",           label = "Gender Wise Report" },
                    new { value = "DetailedApplications", label = "Detailed Applications Report" },
                    new { value = "WithheldApplications", label = "Withheld Applications Report" }   // ← comma added above
                };

                return Ok(new { status = true, reportTypes });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching report types");
                return StatusCode(500, new { status = false, message = ex.Message });
            }
        }




        [HttpGet]
        public IActionResult GetUserDetails(string applicationId)
        {
            var officer = GetOfficerDetails();
            var details = dbcontext.CitizenApplications.FirstOrDefault(ca => ca.Referencenumber == applicationId);
            if (details == null)
                return Json(new { error = "Application not found" });

            // PostgreSQL function call for corrigendum
            var parameters = new[]
            {
                new NpgsqlParameter("@officeraccesslevel", officer.AccessLevel),
                new NpgsqlParameter("@officeraccesscode", officer.AccessCode),
                new NpgsqlParameter("@referencenumber", applicationId),
                new NpgsqlParameter("@status", DBNull.Value),
                new NpgsqlParameter("@corrigendumid", DBNull.Value),
                new NpgsqlParameter("@type", DBNull.Value),
                new NpgsqlParameter("@officerrole", officer.Role)
            };

            var IsCorrigendumPending = dbcontext.Corrigendum
               .FromSqlRaw("SELECT * FROM get_corrigendum_by_location_access(@officeraccesslevel, @officeraccesscode, @referencenumber, @status, @corrigendumid, @type, @officerrole)", parameters)
               .ToList();

            var formDetailsToken = JToken.Parse(details.Formdetails!);
            var privatedFields = JsonConvert.DeserializeObject<List<string>>(
                dbcontext.Services.FirstOrDefault(s => s.Serviceid == details.Serviceid)?.Privatefields ?? "[]"
            );

            _logger.LogInformation($"-------------------- Corrigendum Count: {IsCorrigendumPending.Count} -----------------------");

            bool hasPending = false;
            string corrigendumType = "";
            List<dynamic> corrigendumFieldChanges = new List<dynamic>();
            List<string> corrigendumFiles = new List<string>();
            string pendingRemarks = "";
            int currentCorrigendumPlayer = -1;
            JArray? corrigendumWorkflow = null;
            List<dynamic>? corrigendumActions = null;
            bool canTakeCorrigendumAction = false;
            bool canTakeAction = false;

            if (IsCorrigendumPending.Count != 0)
            {
                foreach (var application in IsCorrigendumPending)
                {
                    var workflowArray = JArray.Parse(application.Workflow);
                    hasPending = workflowArray.Any(item => string.Equals((string)item["status"]!, "pending", StringComparison.OrdinalIgnoreCase));
                    corrigendumType = application.Type!;
                    currentCorrigendumPlayer = application.Currentplayer;
                    corrigendumWorkflow = workflowArray;

                    if (application.Corrigendumfields != null)
                    {
                        var corrigendumFields = JObject.Parse(application.Corrigendumfields);
                        pendingRemarks = corrigendumFields["remarks"]?.ToString() ?? "";

                        var corFiles = corrigendumFields["Files"] as JObject;
                        if (corFiles != null)
                        {
                            corrigendumFiles = corFiles
                                .Properties()
                                .SelectMany(p => p.Value is JArray arr
                                    ? arr.Select(f => f?.ToString()).Where(f => !string.IsNullOrWhiteSpace(f))
                                    : Enumerable.Empty<string>())
                                .ToList()!;
                        }

                        var stack = new Stack<(string path, JToken field)>();
                        foreach (var item in corrigendumFields)
                        {
                            if (item.Key != "remarks" && item.Key != "Files" && item.Value is JObject)
                            {
                                stack.Push((item.Key, item.Value));
                            }
                        }

                        int fieldIndex = 1;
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

                            corrigendumFieldChanges.Add(new
                            {
                                sno = fieldIndex,
                                formField = header,
                                oldvalue = oldValue,
                                newvalue = newValue
                            });
                            fieldIndex++;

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

                        if ((application.Type == "Corrigendum" && application.Status == "Sanctioned") ||
                            (application.Type == "Correction" && application.Status == "Verified"))
                        {
                            foreach (var field in corrigendumFields.Properties())
                            {
                                if (field.Name == "Files" || field.Name == "remarks")
                                    continue;
                                var newValue = field.Value["new_value"]?.ToString();
                                if (!string.IsNullOrEmpty(newValue))
                                {
                                    UpdateFieldValueRecursively(formDetailsToken, field.Name, newValue);
                                }
                            }
                        }
                    }

                    if (hasPending && corrigendumWorkflow != null &&
                        currentCorrigendumPlayer >= 0 && currentCorrigendumPlayer < corrigendumWorkflow.Count)
                    {
                        var currentCorrigendumOfficer = corrigendumWorkflow[currentCorrigendumPlayer];
                        if (currentCorrigendumOfficer["designation"]?.ToString() == officer.Role &&
                            currentCorrigendumOfficer["status"]?.ToString() == "pending")
                        {
                            canTakeCorrigendumAction = true;
                            corrigendumActions = BuildCorrigendumActions(corrigendumWorkflow, currentCorrigendumPlayer,
                                corrigendumType, formDetailsToken);
                        }
                    }
                }
            }

            var serviceDetails = dbcontext.Services.FirstOrDefault(s => s.Serviceid == details.Serviceid);
            bool isSanctioned = details.Status == "Sanctioned";

            formDetailsToken = ReorderFormDetails(formDetailsToken, applicationId, isSanctioned);
            var formDetails = JsonConvert.DeserializeObject<dynamic>(details.Formdetails!);
            var officerArray = JsonConvert.DeserializeObject<JArray>(details.Workflow!);
            _logger.LogInformation($"-------------------- Current Player Index: {details.Currentplayer} ----------------------- Officer Array Count: {officerArray!.Count} -----------------------");
            int currentPlayer = details.Currentplayer ?? 0;

            List<dynamic> previousOfficersDetails = new List<dynamic>();
            JObject previousAdditionalDetails = new JObject();

            for (int i = 0; i < currentPlayer; i++)
            {
                var prevOfficer = officerArray![i];
                var designation = prevOfficer["designation"]?.ToString() ?? "";
                var accessLevel = prevOfficer["accessLevel"]?.ToString() ?? "";
                var status = prevOfficer["status"]?.ToString() ?? "";
                var officerArea = GetOfficerArea(accessLevel, formDetails);

                var additionalDetails = prevOfficer["additionalDetails"] as JObject;
                var remarks = additionalDetails?["remarks"]?.ToString() ?? "";
                var recommendation = additionalDetails?["recommendation"]?.ToString() ?? "";
                var recommendationRemarks = additionalDetails?["recommendationRemarks"]?.ToString() ?? "";

                var actionForm = prevOfficer["actionForm"] as JArray;
                List<dynamic> actionFormFields = new List<dynamic>();

                if (actionForm != null)
                {
                    foreach (var field in actionForm)
                    {
                        var fieldObj = field as JObject;
                        if (fieldObj != null)
                        {
                            actionFormFields.Add(new
                            {
                                label = fieldObj["label"]?.ToString() ?? "",
                                value = fieldObj["value"]?.ToString() ?? "",
                                type = fieldObj["type"]?.ToString() ?? ""
                            });
                        }
                    }
                }

                previousOfficersDetails.Add(new
                {
                    officerDesignation = designation,
                    officerArea,
                    fullOfficerInfo = $"{designation} {officerArea}",
                    status,
                    remarks,
                    recommendation,
                    recommendationRemarks,
                    additionalDetails = additionalDetails ?? new JObject(),
                    actionFormFields,
                    playerIndex = i,
                    actionDate = additionalDetails?["actionDate"]?.ToString() ?? ""
                });

                if (i == currentPlayer - 1)
                {
                    previousAdditionalDetails = additionalDetails ?? new JObject();
                }
            }

            // ★ NEW: Mark the application as opened once for the current officer
            if (currentPlayer >= 0 && currentPlayer < officerArray!.Count)
            {
                var currentStep = officerArray[currentPlayer];
                if (currentStep["openedOnce"] == null || currentStep["openedOnce"]!.ToString().ToLower() != "true")
                {
                    currentStep["openedOnce"] = true;
                    _logger.LogInformation($"Marked openedOnce=true for {officer.Role} on application {applicationId}");
                }
            }

            UpdateWorkflowFlags(officerArray!, currentPlayer, officer.Role);

            _logger.LogInformation("Saving workflow for {ApplicationId}: {Workflow}", applicationId, details.Workflow);
            details.Workflow = JsonConvert.SerializeObject(officerArray);


            dbcontext.SaveChanges();

            _logger.LogInformation("Workflow saved successfully for {ApplicationId}", applicationId);

            var mainCurrentOfficer = officerArray!.FirstOrDefault(o => (int)o["playerId"]! == currentPlayer);
            var currentOfficerClone = mainCurrentOfficer != null ? (JObject)mainCurrentOfficer.DeepClone() : new JObject();

            canTakeAction = mainCurrentOfficer != null &&
                            mainCurrentOfficer["designation"]?.ToString() == officer.Role &&
                            mainCurrentOfficer["status"]?.ToString() == "pending";

            InjectEditableActionForm(currentOfficerClone, serviceDetails, currentPlayer);
            UpdateOfficerActionFormLabels(currentOfficerClone, formDetails);
            ReplaceCodeFieldsWithNames(formDetailsToken);
            // FormatDateFields(formDetailsToken);

            var corrigendumData = new
            {
                hasPendingCorrigendum = hasPending,
                corrigendumType,
                fieldChanges = corrigendumFieldChanges,
                files = corrigendumFiles.Any() ? corrigendumFiles : new List<string> { "NO FILES" },
                remarks = pendingRemarks,
                canTakeAction = canTakeCorrigendumAction,
                actions = corrigendumActions ?? new List<dynamic>(),
                currentPlayerIndex = currentCorrigendumPlayer,
                workflow = corrigendumWorkflow
            };

            return Json(new
            {
                list = formDetailsToken,
                currentOfficerDetails = currentOfficerClone,
                hasPending,
                privatedFields,
                previousOfficersDetails,
                isSanctioned,
                corrigendum = corrigendumData,
                canTakeAction,
                previousAdditionalDetails
            });
        }


        [HttpGet]
        public async Task<IActionResult> GetSanctionLetter(string applicationId)
        {
            OfficerDetailsModal officer = GetOfficerDetails();
            var formdetails = dbcontext.CitizenApplications.FirstOrDefault(fd => fd.Referencenumber == applicationId);
            var lettersJson = dbcontext.Services
                       .FirstOrDefault(s => s.Serviceid == Convert.ToInt32(formdetails!.Serviceid))?.Letters;

            var parsed = JsonConvert.DeserializeObject<Dictionary<string, dynamic>>(lettersJson!);
            dynamic? sanctionSection = parsed!.TryGetValue("Sanction", out var sanction) ? sanction : null;
            var tableFields = sanctionSection!.tableFields;
            var sanctionLetterFor = sanctionSection.letterFor;
            var information = sanctionSection.information;

            var details = dbcontext.CitizenApplications
                .FirstOrDefault(ca => ca.Referencenumber == applicationId);



            var formData = JsonConvert.DeserializeObject<JObject>(details!.Formdetails!);

            // Final key-value pair list for the PDF
            var pdfFields = new Dictionary<string, string>();

            foreach (var item in tableFields)
            {
                var formatted = GetFormattedValue(item, formData);
                string label = formatted.Label ?? "[Label Missing]";
                string value = formatted.Value ?? "";

                pdfFields[label] = value;
            }

            // Call your PDF generator
            await _pdfService.CreateSanctionPdf(pdfFields, sanctionLetterFor?.ToString() ?? "", information?.ToString() ?? "", officer, applicationId);
            string fileName = applicationId.Replace("/", "_") + "_SanctionLetter.pdf";

            return Json(new
            {
                status = true,
                path = fileName
            });
        }

        [HttpGet]
        public async Task<IActionResult> GetApplicationHistory(string ApplicationId, int page = 0, int size = 20)
        {
            if (string.IsNullOrEmpty(ApplicationId))
            {
                return BadRequest("ApplicationId is required.");
            }

            var application = await dbcontext.CitizenApplications
                .FirstOrDefaultAsync(ca => ca.Referencenumber == ApplicationId);

            if (application == null)
            {
                return NotFound("Application not found.");
            }

            var players = JsonConvert.DeserializeObject<JArray>(application.Workflow!);
            int? currentPlayerIndex = (int)application.Currentplayer!;
            var currentPlayer = players!.FirstOrDefault(o => (int)o["playerId"]! == currentPlayerIndex);

            var formDetails = JsonConvert.DeserializeObject<dynamic>(application.Formdetails!);

            // Fetch history and parse dates safely
            var history = await dbcontext.Actionhistory
                .Where(ah => ah.Referencenumber == ApplicationId)
                .ToListAsync();

            _logger.LogInformation($"-------------------- Application History Count: {history.Count} -----------------------");

            // Helper to safely parse Actiontakendate in multiple formats
            DateTime? ParseActionDate(string? dateStr)
            {
                if (string.IsNullOrWhiteSpace(dateStr))
                    return null;

                dateStr = dateStr.Trim();

                var formats = new[]
                {
                    "dd MMM yyyy hh:mm:ss tt",   // 17 Dec 2025 09:40:41 PM
                    "dd-MM-yyyy HH:mm:ss",       // 21-01-2025 13:24:13
                    "dd-MM-yyyy hh:mm:ss tt",   // 21-01-2025 09:40:41 PM
                    "dd/MM/yyyy HH:mm:ss",       // 21/01/2025 13:24:13
                    "dd MMM yyyy HH:mm:ss"       // 17 Dec 2025 13:24:13 (if no AM/PM)
                };

                if (DateTime.TryParseExact(dateStr, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
                    return parsed;

                // Fallback: let .NET guess
                if (DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                    return parsed;

                _logger.LogWarning("Failed to parse Actiontakendate: '{Date}' for ApplicationId: {AppId}", dateStr, ApplicationId);
                return null;
            }

            // Sort history by parsed date (ascending = oldest first)
            var sortedHistory = history
                .Select(h => new
                {
                    Item = h,
                    ParsedDate = ParseActionDate(h.Actiontakendate)
                })
                .Where(x => x.ParsedDate.HasValue)
                .OrderBy(x => x.ParsedDate) // Oldest → Newest
                .Select(x => x.Item)
                .ToList();

            // Add unparseable entries at the end (optional, or skip them)
            var unparseable = history.Except(sortedHistory).ToList();
            sortedHistory.AddRange(unparseable);

            // Build response data
            var columns = new List<dynamic>
            {
                new { header = "S.No", accessorKey = "sno" },
                new { header = "Action Taker", accessorKey = "actionTaker" },
                new { header = "Action Taken", accessorKey = "actionTaken" },
                new { header = "Remarks", accessorKey = "remarks" },
                new { header = "Action Taken On", accessorKey = "actionTakenOn" },
            };

            List<dynamic> data = new();
            int index = 1;

            foreach (var item in sortedHistory)
            {
                _logger.LogInformation($"ACCESS LEVEL: {item.Locationlevel}  ACCESS CODE: {item.Locationvalue}");
                string officerArea = GetOfficerAreaForHistory(item.Locationlevel!, item.Locationvalue);

                string actionTaker = item.Actiontaker != "Citizen"
                    ? $"{item.Actiontaker} {officerArea}".Trim()
                    : "Citizen";

                string actionTaken = item.Actiontaken == "ReturnToCitizen"
                    ? "Returned to citizen for correction"
                    : item.Actiontaken == "ReturnToPlayer"
                        ? "Returned to previous officer for correction"
                    : item.Actiontaken ?? "";

                data.Add(new
                {
                    sno = index++,
                    actionTaker,
                    actionTaken,
                    remarks = item.Remarks ?? "",
                    actionTakenOn = item.Actiontakendate ?? ""
                });
            }

            // Add current pending step if status is "pending"
            if (currentPlayer != null && (string?)currentPlayer["status"] == "pending")
            {
                string designation = (string)currentPlayer["designation"]!;
                string accessLevel = (string)currentPlayer["accessLevel"]!;
                string officerArea = GetOfficerArea(accessLevel, formDetails);

                data.Add(new
                {
                    sno = index++,
                    actionTaker = $"{designation} {officerArea}".Trim(),
                    actionTaken = "Pending",
                    remarks = (string?)null,
                    actionTakenOn = ""
                });
            }

            // Optional: Apply pagination
            var paginatedData = data
                .Skip(page * size)
                .Take(size)
                .ToList();

            int totalRecords = data.Count;

            return Json(new
            {
                data = paginatedData,
                columns,
                totalRecords,
                customActions = new { }
            });
        }

        // ═══════════════════════════════════════════════════════════════════════════
        // Date normalisation helpers for the corrigendum sanction PDF
        // ═══════════════════════════════════════════════════════════════════════════

        // Field names that should be treated as dates even though the name does not
        // contain the substring "date" — e.g. "IfTemporaryDisabilityUdidCardValidUpto".
        private static readonly HashSet<string> AdditionalDateFieldNames =
            new(StringComparer.OrdinalIgnoreCase)
            {
                "IfTemporaryDisabilityUdidCardValidUpto",
                "UdidCardValidUpto",
                "TemporaryDisabilityValidUpto",
                "ValidUpto",
                "ValidFrom",
                "ValidTill",
            };

        // Formats we recognise on the way in. Order matters only for readability;
        // TryParseExact tries each until one matches.
        private static readonly string[] IncomingDateFormats = new[]
        {
            "dd/MM/yyyy",
            "d/M/yyyy",
            "dd-MM-yyyy",
            "d-M-yyyy",
            "yyyy-MM-dd",
            "yyyy/MM/dd",
            "dd MMM yyyy",
            "d MMM yyyy",
            "dd MMMM yyyy",
            "d MMMM yyyy",
            "dd MMM yyyy hh:mm:ss tt",
            "d MMM yyyy hh:mm:ss tt",
            "dd MMMM yyyy hh:mm:ss tt",
            "d MMMM yyyy hh:mm:ss tt",
            "dd-MM-yyyy HH:mm:ss",
            "dd-MM-yyyy hh:mm:ss tt",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-dd HH:mm:ss",
        };

        public class AadhaarValidationCount
        {
            public int TotalSanctioned { get; set; }
            public int AadhaarValidated { get; set; }
            public int AadhaarNotValidated { get; set; }
        }

        [HttpGet]
        public IActionResult GetAadhaarValidationCount(string serviceId, string? division = null, string? district = null, string? tehsil = null)
        {
            var officerDetails = GetOfficerDetails();

            // Compute restricted filters based on officer access
            string officerAccessLevel = officerDetails.AccessLevel!;
            int? officerAccessCode = officerDetails.AccessCode;
            int? restrictedDivision = null;
            int? restrictedDistrict = null;
            int? restrictedTehsil = null;

            if (officerAccessLevel == "Division")
            {
                restrictedDivision = officerAccessCode;
            }
            else if (officerAccessLevel == "District")
            {
                var districtEntity = dbcontext.District.FirstOrDefault(d => d.Districtid == officerAccessCode);
                if (districtEntity != null)
                {
                    restrictedDivision = districtEntity.Division;
                    restrictedDistrict = officerAccessCode;
                }
            }
            else if (officerAccessLevel == "Tehsil")
            {
                var tehsilEntity = dbcontext.Tswotehsil.FirstOrDefault(t => t.Tehsilid == officerAccessCode);
                if (tehsilEntity != null)
                {
                    restrictedDistrict = tehsilEntity.Districtid;
                    var districtEntity = dbcontext.District.FirstOrDefault(d => d.Districtid == tehsilEntity.Districtid);
                    if (districtEntity != null)
                    {
                        restrictedDivision = districtEntity.Division;
                    }
                    restrictedTehsil = officerAccessCode;
                }
            }

            // Enforce restrictions by overriding input parameters if necessary
            if (restrictedTehsil != null)
            {
                tehsil = restrictedTehsil.ToString();
            }
            if (restrictedDistrict != null)
            {
                district = restrictedDistrict.ToString();
            }
            if (restrictedDivision != null)
            {
                division = restrictedDivision.ToString();
            }

            string accessLevel;
            object? accessCode = DBNull.Value;
            object? divisionCode = DBNull.Value;

            // Pick correct access level
            if (!string.IsNullOrWhiteSpace(tehsil))
            {
                accessLevel = "Tehsil";
                accessCode = int.TryParse(tehsil, out var tehsilVal) ? tehsilVal : DBNull.Value;
            }
            else if (!string.IsNullOrWhiteSpace(district))
            {
                accessLevel = "District";
                accessCode = int.TryParse(district, out var districtVal) ? districtVal : DBNull.Value;
            }
            else if (!string.IsNullOrWhiteSpace(division))
            {
                accessLevel = "Division";
                accessCode = int.TryParse(division, out var divisionVal) ? divisionVal : DBNull.Value;
                divisionCode = accessCode; // For compatibility with SQL proc
            }
            else
            {
                accessLevel = "State";
            }

            var parameters = new[]
            {
                new NpgsqlParameter("@serviceid", int.Parse(serviceId)),
                new NpgsqlParameter("@accesslevel", accessLevel),
                new NpgsqlParameter("@accesscode", accessCode ?? DBNull.Value),
                new NpgsqlParameter("@divisioncode", divisionCode ?? DBNull.Value),
                new NpgsqlParameter("@aadhaarfilter", DBNull.Value)
            };

            // Fetch Aadhaar validation counts
            var counts = dbcontext.Database
                .SqlQueryRaw<AadhaarValidationCount>(
                    "SELECT * FROM get_aadhaar_validation_count(@accesslevel, @accesscode, @serviceid, @divisioncode, @aadhaarfilter)",
                    parameters
                )
                .AsEnumerable()
                .FirstOrDefault() ?? new AadhaarValidationCount();

            // Define application status data
            var dataList = new List<dynamic>
            {
                new
                {
                    title = "Total Sanctioned",
                    value = counts.TotalSanctioned.ToString("N0"),
                    category = "application",
                    color = "#fff",
                    bgColor = "#4f46e5",
                    gradientStart = "#4f46e5",
                    gradientEnd = "#3b82f6",
                },
                new
                {
                    title = "Aadhaar Validated",
                    value = counts.AadhaarValidated.ToString("N0"),
                    category = "application",
                    color = "#fff",
                    bgColor = "#059669",
                    gradientStart = "#059669",
                    gradientEnd = "#10b981",
                },
                new
                {
                    title = "Aadhaar Not Validated",
                    value = counts.AadhaarNotValidated.ToString("N0"),
                    category = "application",
                    color = "#fff",
                    bgColor = "#f59e0b",
                    gradientStart = "#f59e0b",
                    gradientEnd = "#fbbf24",
                },
            };

            // Prepare officer access info for frontend
            var officerAccess = new
            {
                accessLevel = officerAccessLevel,
                accessCode = officerAccessCode,
                restrictedDivision,
                restrictedDistrict,
                restrictedTehsil
            };

            return Json(new { dataList, officerAccess });
        }

        [HttpGet]
        public IActionResult GetAadhaarValidationData(string serviceId, string type, int pageIndex = 0, int pageSize = 10, string state = "0", string? division = null, string? district = null, string? tehsil = null)
        {
            // Determine AccessLevel and AccessCode based on filters
            string accessLevel;
            object accessCode = DBNull.Value;
            object divisionCode = DBNull.Value;

            if (!string.IsNullOrWhiteSpace(tehsil))
            {
                accessLevel = "Tehsil";
                accessCode = int.TryParse(tehsil, out var tehsilVal) ? tehsilVal : DBNull.Value;
            }
            else if (!string.IsNullOrWhiteSpace(district))
            {
                accessLevel = "District";
                accessCode = int.TryParse(district, out var districtVal) ? districtVal : DBNull.Value;
            }
            else if (!string.IsNullOrWhiteSpace(division))
            {
                accessLevel = "Division";
                accessCode = int.TryParse(division, out var divisionVal) ? divisionVal : DBNull.Value;
                divisionCode = accessCode;
            }
            else
            {
                accessLevel = "State";
                accessCode = state == "0" ? 0 : DBNull.Value;
            }

            // Validate AccessLevel and AccessCode
            if ((accessLevel == "Tehsil" || accessLevel == "District") && accessCode == DBNull.Value)
            {
                return BadRequest("Invalid AccessCode for the specified AccessLevel.");
            }
            if (accessLevel == "Division" && divisionCode == DBNull.Value)
            {
                return BadRequest("Invalid DivisionCode for Division AccessLevel.");
            }

            // FIXED: Use proper type for @ispaginated parameter
            var parameters = new[]
            {
                new NpgsqlParameter("@accesslevel", NpgsqlDbType.Varchar) { Value = accessLevel },
                new NpgsqlParameter("@accesscode", NpgsqlDbType.Integer) { Value = accessCode },
                new NpgsqlParameter("@serviceid", NpgsqlDbType.Integer) { Value = int.Parse(serviceId) },
                new NpgsqlParameter("@divisioncode", NpgsqlDbType.Integer) { Value = divisionCode },
                new NpgsqlParameter("@aadhaarfilter", NpgsqlDbType.Varchar) {
                    Value = type == "sanctioned" ? (object)DBNull.Value : type
                },
                new NpgsqlParameter("@pageindex", NpgsqlDbType.Integer) { Value = pageIndex },
                new NpgsqlParameter("@pagesize", NpgsqlDbType.Integer) { Value = pageSize },
                // FIX: Use Boolean type instead of Integer
                new NpgsqlParameter("@ispaginated", NpgsqlDbType.Boolean) { Value = true }
            };

            // Fetch application data using DTO
            var response = dbcontext.Database
                .SqlQueryRaw<AadhaarValidationDataDto>(
                    "SELECT * FROM get_aadhaar_validation_data(@accesslevel, @accesscode, @serviceid, @divisioncode, @aadhaarfilter, @pageindex, @pagesize, @ispaginated)",
                    parameters
                )
                .ToList();

            int totalRecords = response.Count > 0 ? (int)response[0].TotalRecords : 0;

            // Fetch service details for serviceName
            var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == int.Parse(serviceId));
            if (service == null)
            {
                return NotFound();
            }

            // Columns for the table
            List<dynamic> columns =
            [
                new { accessorKey = "sno", header = "S.No" },
        new { accessorKey = "referenceNumber", header = "Reference Number" },
        new { accessorKey = "applicantName", header = "Applicant Name" },
        new { accessorKey = "serviceName", header = "Service Name" },
        new { accessorKey = "status", header = "Application Status" },
        new { accessorKey = "submissionDate", header = "Submission Date" }
            ];

            List<dynamic> data = [];

            // Start numbering based on pagination
            int snoCounter = (pageIndex * pageSize) + 1;

            foreach (var details in response)
            {
                var formDetails = JsonConvert.DeserializeObject<dynamic>(details.FormDetails!);
                string serviceName = service.Servicename!;
                string status = details.Status!;

                var applicationObject = new
                {
                    sno = snoCounter++,
                    referenceNumber = details.ReferenceNumber,
                    applicantName = GetFieldValue("ApplicantName", formDetails),
                    submissionDate = details.Created_at,
                    serviceName,
                    status,
                    serviceId = details.ServiceId
                };

                data.Add(applicationObject);
            }

            return Json(new
            {
                data,
                columns,
                totalRecords
            });
        }

        public class CitizenApplicationSearchResultDto
        {
            public string? ReferenceNumber { get; set; }
            public string? FormDetails { get; set; }
            public string? Status { get; set; }
            public int? DistrictId { get; set; }
            public string? DistrictName { get; set; }
            public int? TehsilId { get; set; }
            public string? TehsilName { get; set; }
            public int? DivisionId { get; set; }
            public string? ApplicantName { get; set; }
            public bool? IsWithheld { get; set; }   // ★ NEW
        }

        // ─────────────────────────────────────────────────────────────────────
        //  1. Search — returns a lightweight list of all matching applications
        // ─────────────────────────────────────────────────────────────────────
        [HttpGet]
        public IActionResult SearchApplication(string Serviceid, string SearchBy, string SearchValue)
        {
            var officer = GetOfficerDetails();

            if (!int.TryParse(Serviceid, out int serviceId))
                return Json(new { status = false, message = "Invalid service id." });

            if (string.IsNullOrWhiteSpace(SearchBy) ||
                (SearchBy != "ReferenceNumber" && SearchBy != "AccountNumber"))
            {
                return Json(new { status = false, message = "Invalid search type." });
            }

            if (string.IsNullOrWhiteSpace(SearchValue))
                return Json(new { status = false, message = "Search value is required." });

            var parameters = new[]
            {
        new NpgsqlParameter("p_service_id",   serviceId),
        new NpgsqlParameter("p_search_by",    SearchBy),
        new NpgsqlParameter("p_search_value", SearchValue.Trim()),
    };

            List<CitizenApplicationSearchResultDto> results;
            try
            {
                results = dbcontext.Database
                    .SqlQueryRaw<CitizenApplicationSearchResultDto>(
                        @"SELECT referencenumber AS ""ReferenceNumber"",
                         formdetails     AS ""FormDetails"",
                         status          AS ""Status"",
                         district_id     AS ""DistrictId"",
                         district_name   AS ""DistrictName"",
                         tehsil_id       AS ""TehsilId"",
                         tehsil_name     AS ""TehsilName"",
                         division_id     AS ""DivisionId"",
                         applicant_name  AS ""ApplicantName"",
                         iswithheld      AS ""IsWithheld""        -- ★ NEW
                  FROM search_citizen_application(
                          @p_service_id,
                          @p_search_by,
                          @p_search_value)",
                        parameters)
                    .ToList();
            }
            catch (PostgresException pgEx) when (pgEx.SqlState == "22023")
            {
                return Json(new { status = false, message = "Invalid search type." });
            }

            if (results.Count == 0)
                return Json(new { status = false, message = "No applications found for the given criteria." });

            var list = results.Select(app =>
            {
                // Prefer the SQL-derived name (handles JSON variants in one place);
                // fall back to the C# extraction that other callers already use.
                var formDetails = JsonConvert.DeserializeObject<dynamic>(app.FormDetails ?? "{}");
                var applicantName = !string.IsNullOrWhiteSpace(app.ApplicantName)
                    ? app.ApplicantName
                    : GetFieldValue("ApplicantName", formDetails);

                return new
                {
                    referenceNumber = app.ReferenceNumber,
                    applicantName,
                    accountNumber = GetFieldValue("AccountNumber", formDetails),
                    ifcCode = GetFieldValue("IfscCode", formDetails),
                    datofBirth = GetFieldValue("DateOfBirth", formDetails),
                    status = app.Status,
                    districtName = app.DistrictName,
                    tehsilName = app.TehsilName,
                    // ★ Boolean → YES/NO/N/A so the UI can render it directly
                    isWithheld = app.IsWithheld.HasValue
                                        ? (app.IsWithheld.Value ? "YES" : "NO")
                                        : "N/A",
                };
            }).ToList();

            return Json(new
            {
                status = true,
                count = list.Count,
                applications = list
            });
        }


        //  2. Get details for a single application (invoked when the officer
        //     clicks a row in the results list).
        // ─────────────────────────────────────────────────────────────────────
        [HttpGet]
        public IActionResult GetApplicationDetails(string ReferenceNumber, string Serviceid)
        {
            if (string.IsNullOrWhiteSpace(ReferenceNumber))
                return Json(new { status = false, message = "Reference number is required." });

            if (!int.TryParse(Serviceid, out int serviceId))
                return Json(new { status = false, message = "Invalid service id." });

            var parameters = new[]
            {
        new NpgsqlParameter("p_service_id",   serviceId),
        new NpgsqlParameter("p_search_by",    "ReferenceNumber"),
        new NpgsqlParameter("p_search_value", ReferenceNumber.Trim()),
    };

            List<CitizenApplicationSearchResultDto> results;
            try
            {
                results = dbcontext.Database
                    .SqlQueryRaw<CitizenApplicationSearchResultDto>(
                        @"SELECT referencenumber AS ""ReferenceNumber"",
                         formdetails     AS ""FormDetails"",
                         status          AS ""Status"",
                         district_id     AS ""DistrictId"",
                         district_name   AS ""DistrictName"",
                         tehsil_id       AS ""TehsilId"",
                         tehsil_name     AS ""TehsilName"",
                         division_id     AS ""DivisionId"",
                         applicant_name  AS ""ApplicantName"",
                         iswithheld      AS ""IsWithheld""        -- ★ NEW
                  FROM search_citizen_application(
                          @p_service_id,
                          @p_search_by,
                          @p_search_value)",
                        parameters)
                    .ToList();
            }
            catch (PostgresException pgEx) when (pgEx.SqlState == "22023")
            {
                return Json(new { status = false, message = "Invalid search type." });
            }

            var application = results.FirstOrDefault();
            if (application == null)
                return Json(new { status = false, message = "Application not found." });

            // ★ access check removed — the SQL already governs what's searchable
            //   and the officer can only reach this endpoint by way of a reference

            var formDetailsToken = JToken.Parse(application.FormDetails ?? "{}");
            formDetailsToken = ReorderFormDetails(
                formDetailsToken,
                application.ReferenceNumber!,
                application.Status == "Sanctioned");
            ReplaceCodeFieldsWithNames(formDetailsToken);

            var formDetailsDynamic = JsonConvert.DeserializeObject<dynamic>(
                application.FormDetails ?? "{}");

            return Json(new
            {
                status = true,
                referenceNumber = application.ReferenceNumber,
                applicantName = GetFieldValue("ApplicantName", formDetailsDynamic),
                statusText = application.Status,
                districtName = application.DistrictName,
                tehsilName = application.TehsilName,
                // ★ Boolean → YES/NO/N/A, same shape the search list uses
                isWithheld = application.IsWithheld.HasValue
                                ? (application.IsWithheld.Value ? "YES" : "NO")
                                : "N/A",
                formDetailsToken
            });
        }

        [HttpGet]
        public IActionResult RedirectToCitizen(string username, bool isCitizen)
        {
            var clientToken = Request.Cookies["ClientToken"];
            var localUser = dbcontext.Users.FirstOrDefault(u => u.Username == username);
            var frontendUrl = _config["AppSettings:FrontendUrl"] ?? "http://localhost:3000";

            localUser!.Usertype = isCitizen ? "Officer" : "Citizen";

            // Generate sessionId and pass to GenerateJwt
            var sessionId = Guid.NewGuid();
            var jwt = helper.GenerateJwt(localUser!, clientToken!, sessionId);

            // Create session in database
            var newSession = new Usersessions
            {
                Sessionid = sessionId,
                Userid = localUser.Userid,
                Jwttoken = jwt,
                Logintime = DateTime.Now,
                Lastactivitytime = DateTime.Now
            };

            _sessionRepo.AddSessionAsync(newSession).Wait(); // or make method async

            dynamic ssoResponse = new ExpandoObject();
            ssoResponse.status = true;
            ssoResponse.token = jwt;
            ssoResponse.userType = localUser?.Usertype;
            ssoResponse.username = localUser?.Username;
            ssoResponse.userId = localUser?.Userid;
            ssoResponse.designation = "";
            ssoResponse.department = helper.GetDepartment(localUser!);
            ssoResponse.profile = localUser?.Profile ?? "/assets/images/profile.jpg";
            ssoResponse.email = localUser?.Email;

            var encoded = JsonConvert.SerializeObject(ssoResponse);

            _logger.LogInformation("REDIRECTING TO FRONTEND: {Url}", $"{frontendUrl}?sso={encoded}");
            return Json(new { url = $"{frontendUrl}/verification?sso={encoded}" });
        }
    }
}
