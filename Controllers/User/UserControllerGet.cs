using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Microsoft.AspNetCore.Authorization;

namespace SahayataNidhi.Controllers.User
{
    public partial class UserController
    {
        /// <summary>
        /// Safely parses the Actiontakendate string for sorting.
        /// Canonical write format: "dd MMM yyyy hh:mm:ss tt" (see HelperFunctions.cs).
        /// Falls back to common legacy formats; unparsable values sort last.
        /// </summary>
        private static readonly string[] ActionResultDateFormats =
        [
            "dd MMM yyyy hh:mm:ss tt",   // e.g. 19 Aug 2026 04:14:28 PM (canonical)
            "dd-MM-yyyy HH:mm:ss",       // e.g. 19-08-2026 16:14:28 (legacy)
            "dd MMM yyyy HH:mm:ss",
            "yyyy-MM-dd HH:mm:ss",
        ];

        private static DateTime ParseActionDate(string? actionTakendate)
        {
            if (string.IsNullOrWhiteSpace(actionTakendate))
                return DateTime.MinValue;

            if (DateTime.TryParseExact(
                    actionTakendate,
                    ActionResultDateFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var parsed))
                return parsed;

            // Last resort: culture-aware parse so unexpected formats never crash the API
            return DateTime.TryParse(actionTakendate, out var fallback) ? fallback : DateTime.MinValue;
        }

        public string? GetSanctionedCorrigendum(dynamic Workflow, string id)
        {
            foreach (var item in Workflow)
            {
                if ((string)item.status == "sanctioned")
                {
                    return id;
                }
            }

            return null; // Return null only if no "sanctioned" status was found
        }

        public IActionResult GetFormFields(string referenceNumber)
        {
            var application = dbcontext.CitizenApplications.FirstOrDefault(ca => ca.Referencenumber == referenceNumber);
            return Json(new { status = true, formDetails = JsonConvert.DeserializeObject<dynamic>(application!.Formdetails!) });
        }

        [HttpGet]
        public IActionResult GetFormDetails(string applicationId)
        {
            var details = dbcontext.CitizenApplications
                          .FirstOrDefault(ca => ca.Referencenumber == applicationId);

            if (details == null)
                return NotFound($"Application ID {applicationId} not found.");

            if (string.IsNullOrWhiteSpace(details.Formdetails))
                return BadRequest("Formdetails is empty.");

            dynamic formDetails;
            try
            {
                formDetails = JsonConvert.DeserializeObject<dynamic>(details.Formdetails)!;
            }
            catch (JsonException)
            {
                return BadRequest("Malformed JSON in Formdetails.");
            }

            if (!string.IsNullOrWhiteSpace(details.Additionaldetails))
            {
                dynamic additionalDetails;
                try
                {
                    additionalDetails = JsonConvert.DeserializeObject<dynamic>(details.Additionaldetails)!;
                }
                catch (JsonException)
                {
                    return BadRequest("Malformed JSON in Additionaldetails.");
                }

                return Json(new { formDetails, additionalDetails });
            }

            return Json(new { formDetails, Additionaldetails = "" });
        }


        public IActionResult IncompleteApplications(int pageIndex = 0, int pageSize = 10)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            var applications = dbcontext.CitizenApplications
                .Where(u => u.CitizenId.ToString() == userIdClaim && u.Status == "Incomplete")
                // 🌟 NEW: Exclude applications that have any payment request entry
                .Where(u => !dbcontext.CscPaymentRequest.Any(p => p.Applicationno == u.Referencenumber))
                .ToList();

            var totalRecords = applications.Count;
            var pagedApplications = applications.Skip(pageIndex * pageSize).Take(pageSize).ToList();

            var columns = new List<dynamic>
            {
                new { header = "S.No", accessorKey = "sno" },
                new { header = "Reference Number", accessorKey = "referenceNumber" },
                new { header = "Save Date", accessorKey = "saveDate" },
            };

            List<dynamic> data = new List<dynamic>();
            int index = 0;

            foreach (var application in pagedApplications)
            {
                List<dynamic> actions = new List<dynamic>();
                actions.Add(new { id = (pageIndex * pageSize) + index + 1, tooltip = "Edit", color = "#10B981", actionFunction = "IncompleteForm" });

                data.Add(new
                {
                    sno = (pageIndex * pageSize) + index + 1,
                    referenceNumber = application.Referencenumber,
                    serviceId = application.Serviceid,
                    saveDate = application.CreatedAt,
                    customActions = actions
                });
                index++;
            }

            return Json(new { data, columns, totalRecords });
        }

        public IActionResult PaymentApplications(int pageIndex = 0, int pageSize = 10)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            // 1. Get all applications that have at least one payment request
            var query = from app in dbcontext.CitizenApplications
                        join pay in dbcontext.CscPaymentRequest on app.Referencenumber equals pay.Applicationno
                        where app.CitizenId.ToString() == userIdClaim
                        select new { app, pay };

            // 2. Group by Application to get the LATEST payment request per application
            var groupedQuery = query
                .GroupBy(x => x.app.Referencenumber)
                .Select(g => new
                {
                    Application = g.First().app,
                    LatestPayment = g.OrderByDescending(x => x.pay.CrDate).First().pay
                });

            var totalRecords = groupedQuery.Count();

            // 3. Paginate
            var pagedGrouped = groupedQuery
                .Skip(pageIndex * pageSize)
                .Take(pageSize)
                .ToList();

            // 4. Fetch latest CSC Responses for the "authstatus" check (Legacy Reconcile logic)
            // 🌟 FIX: Ensure null safety for MerchantTxn to satisfy compiler constraints
            var merchantTxns = pagedGrouped
                .Select(x => x.LatestPayment.MerchantTxn)
                .Where(m => m != null)
                .Cast<string>()
                .ToList();

            var responses = dbcontext.CscPaymentResponse
                .Where(r => r.MerchantTxn != null && merchantTxns.Contains(r.MerchantTxn))
                .GroupBy(r => r.MerchantTxn!) // Force non-null for grouping
                .Select(g => g.OrderByDescending(x => x.CrDate).First())
                .ToDictionary(r => r.MerchantTxn!, r => r); // Force non-null for dictionary key

            var columns = new List<dynamic>
    {
        new { header = "S.No", accessorKey = "sno" },
        new { header = "Reference Number", accessorKey = "referenceNumber" },
        new { header = "Save Date", accessorKey = "saveDate" },
        new { header = "Payment Status", accessorKey = "paymentStatus" },
        new { header = "CSC Status Code", accessorKey = "cscStatus" }
    };

            List<dynamic> data = new List<dynamic>();
            int index = 0;

            // Legacy final states that hide the Reconcile button
            var finalAuthStates = new HashSet<string> { "100", "101", "102", "103", "106", "000", "905" };

            foreach (var item in pagedGrouped)
            {
                List<dynamic> actions = new List<dynamic>();
                var app = item.Application;
                var pay = item.LatestPayment;

                // 🌟 FIX: Use null-coalescing to ensure we pass a non-null string to TryGetValue
                responses.TryGetValue(pay.MerchantTxn ?? "", out var response);
                string authStatus = response?.TxnStatus ?? "NA"; // This is the legacy 'authstatus'
                string displayPaymentStatus = pay.TxnStatus ?? "PENDING";

                // 🌟 LEGACY RECONCILE LOGIC:
                // Show if: Payment Not Success AND Service != 25 AND AuthStatus not in final states
                if (pay.TxnStatus != "SUCCESS" && app.Serviceid != 25 && !finalAuthStates.Contains(authStatus))
                {
                    actions.Add(new
                    {
                        id = (pageIndex * pageSize) + index + 1,
                        tooltip = "Reconcile",
                        color = "#F59E0B", // Amber
                        actionFunction = "ReconcilePayment"
                    });
                }

                // Allow Retry if not successful
                if (pay.TxnStatus != "SUCCESS")
                {
                    actions.Add(new
                    {
                        id = (pageIndex * pageSize) + index + 2,
                        tooltip = "Retry Payment",
                        color = "#3B82F6", // Blue
                        actionFunction = "RetryPayment"
                    });
                }

                // Allow viewing Acknowledgement if successful
                if (pay.TxnStatus == "SUCCESS")
                {
                    actions.Add(new
                    {
                        id = (pageIndex * pageSize) + index + 3,
                        tooltip = "View Acknowledgement",
                        color = "#10B981", // Green
                        actionFunction = "ViewAcknowledgement"
                    });
                }

                data.Add(new
                {
                    sno = (pageIndex * pageSize) + index + 1,
                    referenceNumber = app.Referencenumber,
                    serviceId = app.Serviceid,
                    saveDate = app.CreatedAt,
                    paymentStatus = displayPaymentStatus,
                    cscStatus = authStatus,
                    merchantTxn = pay.MerchantTxn,
                    customActions = actions
                });
                index++;
            }

            return Json(new { data, columns, totalRecords });
        }



        public async Task<IActionResult> GetInitiatedApplications(int pageIndex = 0, int pageSize = 10)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            _logger.LogInformation($"User ID from claims: {userIdClaim}");

            if (!int.TryParse(userIdClaim, out int userId))
            {
                return BadRequest("Invalid user ID.");
            }

            var userIdParam = new NpgsqlParameter("userid", userId);
            var pageIndexParam = new NpgsqlParameter("pageindex", pageIndex);
            var pageSizeParam = new NpgsqlParameter("pagesize", pageSize);
            var isPaginatedParam = new NpgsqlParameter("ispaginated", true);

            var applications = dbcontext.CitizenApplications
                .FromSqlRaw("SELECT * FROM get_initiated_applications({0}, {1}, {2}, {3})",
                    userIdParam.Value, pageIndexParam.Value, pageSizeParam.Value, isPaginatedParam.Value)
                .ToList();

            var totalRecords = await dbcontext.CitizenApplications
                .CountAsync(ca => ca.CitizenId == userId && ca.Status != "Incomplete");

            // =====================================================================
            //                       COLUMNS
            // =====================================================================
            var columns = new List<dynamic>
            {
                new { header = "S.No",              accessorKey = "sno" },
                new { header = "Service Name",      accessorKey = "serviceName" },
                new { header = "Reference Number",  accessorKey = "referenceNumber" },
                new { header = "Applicant Name",    accessorKey = "applicantName" },
                new { header = "Currently With",    accessorKey = "currentlyWith" },
                new { header = "Submission Date",   accessorKey = "submissionDate" },
                new { header = "Status",            accessorKey = "status" },
                new { header = "Officer Remarks",   accessorKey = "officerRemarks" }   // ★ NEW
            };

            List<dynamic> data = new List<dynamic>();
            int rowIndex = 0;

            var actionMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                {"pending", "Pending"},
                {"forwarded", "Forwarded"},
                {"sanctioned", "Sanctioned"},
                {"returned", "Returned"},
                {"rejected", "Rejected"},
                {"returntoedit", "Returned to citizen for correction"},
                {"Deposited", "Inserted to Bank File"},
                {"Dispatched", "Payment Under Process"},
                {"Disbursed", "Payment Disbursed"},
                {"Failure", "Payment Failed"}
            };

            foreach (var application in applications)
            {
                var formDetails = string.IsNullOrEmpty(application.Formdetails)
                    ? null
                    : JsonConvert.DeserializeObject<dynamic>(application.Formdetails);

                var officers = string.IsNullOrEmpty(application.Workflow)
                    ? null
                    : JsonConvert.DeserializeObject<JArray>(application.Workflow);

                int currentPlayer = application.Currentplayer ?? -1;

                string officerDesignation = "Unknown";
                string officerAccessLevel = "Unknown";
                string workflowStatus = "pending";
                string officerArea = "";
                string officerRemarks = "";   // ★ NEW

                _logger.LogInformation($"Processing ApplicationId: {application.Referencenumber}, Currentplayer: {currentPlayer}, Officers Count: {officers?.Count} Officers Data: {application.Workflow}");

                // ── Current officer slot ─────────────────────────────────────────
                if (officers != null &&
                    currentPlayer >= 0 &&
                    currentPlayer < officers.Count &&
                    officers[currentPlayer] is JObject currentOfficer)
                {
                    officerDesignation = currentOfficer["designation"]?.ToString() ?? "Unknown";
                    officerAccessLevel = currentOfficer["accessLevel"]?.ToString() ?? "Unknown";
                    workflowStatus = currentOfficer["status"]?.ToString() ?? "pending";
                }

                // ★ NEW: walk backwards through workflow for the latest non-empty remarks.
                //   Current officer's remarks are often empty (they haven't acted yet),
                //   so fall back to the most recent step that actually wrote a remark.
                if (officers != null && officers.Count > 0)
                {
                    for (int i = officers.Count - 1; i >= 0; i--)
                    {
                        if (officers[i] is not JObject step) continue;

                        var r = step["remarks"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(r))
                        {
                            officerRemarks = r.Trim();
                            break;
                        }
                    }
                }

                string serviceName = dbcontext.Services
                    .FirstOrDefault(s => s.Serviceid == application.Serviceid)?.Servicename ?? "Unknown Service";

                officerArea = GetOfficerArea(officerAccessLevel, formDetails);

                var Corrigendum = dbcontext.Corrigendum
                    .Where(co => co.Referencenumber == application.Referencenumber)
                    .ToList();

                var corrigendumIds = new List<string>();
                foreach (var item in Corrigendum)
                {
                    string value = GetSanctionedCorrigendum(
                        JsonConvert.DeserializeObject<dynamic>(item.Workflow),
                        item.Corrigendumid);
                    if (!string.IsNullOrEmpty(value))
                    {
                        corrigendumIds.Add(value);
                    }
                }

                var actions = new List<dynamic>();

                if (workflowStatus != "returntoedit" && workflowStatus != "sanctioned")
                {
                    actions.Add(new { tooltip = "View", color = "#10B981", actionFunction = "CreateTimeLine" });
                }
                else if (workflowStatus == "sanctioned")
                {
                    actions.Add(new { tooltip = "View", color = "#10B981", actionFunction = "CreateTimeLine" });

                    var ifSanctionedLetter = dbcontext.Userdocuments
                        .FirstOrDefault(sl => sl.Filename == application.Referencenumber + "_SanctionLetter.pdf");
                    if (ifSanctionedLetter != null)
                    {
                        actions.Add(new { tooltip = "Download SL", color = "#10B981", actionFunction = "DownloadSanctionLetter" });
                    }

                    int corrigendumIndex = 1;
                    foreach (string id in corrigendumIds)
                    {
                        actions.Add(new
                        {
                            tooltip = "Download CRG " + corrigendumIndex,
                            corrigendumId = id,
                            color = "#10B981",
                            actionFunction = "DownloadCorrigendum"
                        });
                        corrigendumIndex++;
                    }
                }
                else
                {
                    actions.Add(new { tooltip = "Edit Form", color = "#10B981", actionFunction = "EditForm" });
                }

                if (application.Status == "Sanctioned")
                {
                    var activeExpirations = await dbcontext.ApplicationExpirations
                        .Include(ae => ae.ExpirationType)
                        .Where(ae => ae.Referencenumber == application.Referencenumber)
                        .Where(ae => ae.IsActive == true)
                        .ToListAsync();

                    bool hasInitiatedCorrection = await dbcontext.Corrigendum
                        .AnyAsync(co => co.Referencenumber == application.Referencenumber && co.Status == "Initiated");

                    foreach (var exp in activeExpirations)
                    {
                        if (hasInitiatedCorrection) break;

                        var expType = exp.ExpirationType;
                        if (expType == null) continue;

                        DateOnly reminderStart = exp.ExpirationDate;
                        if (!string.IsNullOrEmpty(expType.ReminderBefore))
                        {
                            if (TryParseInterval(expType.ReminderBefore, out TimeSpan reminderBefore))
                            {
                                reminderStart = exp.ExpirationDate.AddDays((int)-reminderBefore.TotalDays);
                            }
                        }

                        var today = DateOnly.FromDateTime(DateTime.Today);
                        bool isExpiringSoon = today >= reminderStart && today <= exp.ExpirationDate;

                        // if (isExpiringSoon)
                        // {
                        //     string tooltip = $"Update {expType.ExpirationName}";
                        //     string tooltipText = $"To update {expType.ExpirationName} as its validity is expiring soon.";

                        //     actions.Add(new
                        //     {
                        //         tooltip,
                        //         tooltipText,
                        //         color = "#10B981",
                        //         actionFunction = "UpdateExpiringDocument",
                        //         expirationTypeId = exp.ExpirationTypeId,
                        //         expirationTypeName = expType.ExpirationName
                        //     });
                        // }
                    }
                }

                data.Add(new
                {
                    sno = (pageIndex * pageSize) + rowIndex + 1,
                    serviceName,
                    referenceNumber = application.Referencenumber,
                    applicantName = GetFieldValue("ApplicantName", formDetails),
                    currentlyWith = $"{officerDesignation} {officerArea}".Trim(),
                    status = actionMap.TryGetValue(workflowStatus, out var displayStatus)
                        ? displayStatus
                        : workflowStatus,
                    submissionDate = DateTime.TryParse(application.CreatedAt, out var createdAt)
                        ? createdAt.ToString("dd MMM yyyy")
                        : "",
                    officerRemarks,   // ★ NEW
                    serviceId = application.Serviceid,
                    customActions = actions
                });

                rowIndex++;
            }

            data = data
                .OrderByDescending(d =>
                {
                    return DateTime.TryParseExact(
                        d.submissionDate?.ToString(),
                        "dd MMM yyyy",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out DateTime parsedDate)
                        ? parsedDate
                        : DateTime.MinValue;
                })
                .ToList();

            return Json(new { data, columns, totalRecords });
        }        // Helper method to parse interval strings (same as in CronServices)


        private bool TryParseInterval(string intervalStr, out TimeSpan interval)
        {
            interval = TimeSpan.Zero;
            var parts = intervalStr.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) return false;
            if (!int.TryParse(parts[0], out int value)) return false;

            switch (parts[1].ToLower())
            {
                case "year":
                case "years":
                    interval = TimeSpan.FromDays(value * 365);
                    return true;
                case "month":
                case "months":
                    interval = TimeSpan.FromDays(value * 30);
                    return true;
                case "day":
                case "days":
                    interval = TimeSpan.FromDays(value);
                    return true;
                default:
                    return false;
            }
        }
        [HttpGet]
        public async Task<IActionResult> GetApplicationHistory(string ApplicationId, int page, int size)
        {
            if (string.IsNullOrEmpty(ApplicationId))
            {
                return BadRequest("ApplicationId is required.");
            }


            var application = await dbcontext.CitizenApplications.FirstOrDefaultAsync(ca => ca.Referencenumber == ApplicationId);

            _logger.LogInformation($"Fetching history for ApplicationId: {ApplicationId} Workflow: {application?.Workflow} Currentplayer: {application?.Currentplayer}");
            var players = JsonConvert.DeserializeObject<dynamic>(application!.Workflow!) as JArray;
            int currentPlayerIndex = (int)application.Currentplayer!;
            var currentPlayer = players!.FirstOrDefault(o => (int)o["playerId"]! == currentPlayerIndex);
            var history = (await dbcontext.Actionhistory
            .Where(ah => ah.Referencenumber == ApplicationId &&
                        !ah.Actiontaken.Contains("Withheld"))
            .ToListAsync())
            .OrderBy(ah => ParseActionDate(ah.Actiontakendate))
            .ToList();
            var formDetails = JsonConvert.DeserializeObject<dynamic>(application.Formdetails!);
            int totalRecords = history.Count;

            var columns = new List<dynamic>
            {
                new { header = "S.No", accessorKey="sno" },
                new { header = "Action Taker", accessorKey="actionTaker" },
                new { header = "Action Taken",accessorKey="actionTaken" },
                new { header = "Remarks", accessorKey="remarks" },
                new { header = "Action Taken On",accessorKey="actionTakenOn" },
            };
            int index = 1;
            List<dynamic> data = [];
            foreach (var item in history)
            {
                string officerArea = GetOfficerAreaForHistory(item.Locationlevel!, item.Locationvalue);

                data.Add(new
                {
                    sno = index,
                    actionTaker = item.Actiontaker != "Citizen" ? item.Actiontaker + " " + officerArea : item.Actiontaker,
                    actionTaken = item.Actiontaken! == "ReturnToCitizen" ? "Returned to citizen for correction" : item.Actiontaken,
                    remarks = item.Remarks,
                    actionTakenOn = DateTime.TryParseExact(
                        item.Actiontakendate,
                        "dd-MM-yyyy HH:mm:ss",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var dt)
                            ? dt.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)
            : ""
                });
                index++;
            }

            if ((string)currentPlayer!["status"]! == "pending")
            {
                string designation = (string)currentPlayer["designation"]!;
                string accessLevel = (string)currentPlayer["accessLevel"]!;
                string officerArea = GetOfficerArea(accessLevel, formDetails);
                data.Add(new
                {
                    sno = index,
                    actionTaker = currentPlayer["designation"] + " " + officerArea,
                    actionTaken = currentPlayer["status"],
                    actionTakenOn = "",
                });
                totalRecords++;
            }

            return Json(new { data, columns, totalRecords, customActions = new { } });
        }

        public IActionResult GetServices(int pageIndex = 0, int pageSize = 10)
        {
            // Fetch and materialize all active services
            var services = dbcontext.Services
                .Where(s => s.Active == true)
                .ToList();

            var totalCount = services.Count;

            // Apply pagination
            var pagedServices = services
                .Skip(pageIndex * pageSize)
                .Take(pageSize)
                .ToList();

            _logger.LogInformation($"----------SERVICES COUNT: {totalCount}---------------------------");

            // Define table columns
            var columns = new List<dynamic>
            {
                new { header = "S.No", accessorKey = "sno" },
                new { header = "Service Name", accessorKey = "servicename" },
                new { header = "Department", accessorKey = "department" }
            };

            // Prepare paginated data with embedded customActions
            List<dynamic> data = [];
            int index = 0;

            foreach (var item in pagedServices)
            {
                int serialNo = (pageIndex * pageSize) + index + 1;
                var department = dbcontext.Departments.FirstOrDefault(d => d.Departmentid == item.Departmentid)?.Departmentname ?? "N/A";

                var row = new
                {
                    sno = serialNo,
                    servicename = item.Servicename,
                    department = department,
                    serviceId = item.Serviceid,
                    customActions = new List<dynamic>
                {
                    new
                    {
                        tooltip = "Apply",
                        color = "#10B981",
                        actionFunction = "OpenForm",
                        parameters = new[] { item.Serviceid }
                    }
                }
                };

                data.Add(row);
                index++;
            }

            return Json(new
            {
                status = true,
                data,
                columns,
                totalCount
            });
        }

        [HttpGet]
        public dynamic? GetUserDetails()
        {
            _logger.LogInformation("All claims: {Claims}",
        string.Join(", ", User.Claims.Select(c => $"{c.Type}={c.Value}")));
            // Retrieve userId from JWT token
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (userId == null)
            {
                return null; // Handle case where userId is not available
            }

            int initiated = dbcontext.CitizenApplications
                .Where(u => u.CitizenId.ToString() == userId && u.Status != "Incomplete")
                .Count();
            int incomplete = dbcontext.CitizenApplications
                .Where(u => u.CitizenId.ToString() == userId && u.Status == "Incomplete")
                .Count();

            var userDetails = dbcontext.Users.FirstOrDefault(u => u.Userid.ToString() == userId);

            var details = new
            {
                userDetails!.Name,
                userDetails.Username,
                userDetails.Profile,
                userDetails.Email,
                userDetails.Mobilenumber,
                userDetails.Backupcodes,
                initiated,
                incomplete,
            };

            return details;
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
                    return NotFound($"Sanction letter for FileName {fileName} not found.");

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
        public IActionResult GetAcknowledgement(string ApplicationId)
        {
            string fileName = ApplicationId.Replace("/", "_") + "Acknowledgement.pdf";

            string fullPath = "Base/DisplayFile?filename=" + fileName;

            return Json(new { fullPath });
        }

        [HttpGet]
        public IActionResult GetExpiringDocumentDetails(string Serviceid, string referenceNumber)
        {
            // Validate Serviceid
            if (!int.TryParse(Serviceid, out int serviceId))
            {
                _logger.LogError($"Invalid Serviceid: {Serviceid}");
                return Json(new { status = false, message = "Invalid Serviceid. Must be a valid integer." });
            }

            // Retrieve service
            var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == serviceId);
            if (service == null)
            {
                _logger.LogError($"Service not found for Serviceid: {serviceId}");
                return Json(new { status = false, message = "Service not found." });
            }

            // Validate referenceNumber
            var application = dbcontext.CitizenApplications.FirstOrDefault(ca => ca.Referencenumber == referenceNumber);
            if (application == null)
            {
                _logger.LogError($"Application not found for Referencenumber: {referenceNumber}");
                return Json(new { status = false, message = "Application not found." });
            }

            try
            {
                // Parse FormElement JSON
                var formElementObj = JArray.Parse(service.Formelement!);
                if (formElementObj == null || !formElementObj.Any())
                {
                    _logger.LogError($"FormElement is empty or invalid for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "FormElement is empty or invalid." });
                }

                // Find Pension Type section
                var pensionTypeSection = formElementObj.FirstOrDefault(s => s["section"]?.ToString() == "Pension Type");
                if (pensionTypeSection == null)
                {
                    _logger.LogError($"Pension Type section not found in FormElement for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "Pension Type section not found." });
                }

                // Find PensionType field
                var fieldsArray = pensionTypeSection["fields"] as JArray;
                if (fieldsArray == null)
                {
                    _logger.LogError($"No fields found in Pension Type section for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "No fields found in Pension Type section." });
                }

                var pensionTypeField = fieldsArray.FirstOrDefault(f => f["name"]?.ToString().Trim() == "PensionType");
                if (pensionTypeField == null)
                {
                    _logger.LogError($"PensionType field not found in Pension Type section for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "PensionType field not found." });
                }

                // Verify PHYSICALLY CHALLENGED PERSON option
                bool hasPhysicallyChallengedOption = (pensionTypeField["options"] as JArray)?
                    .Any(o => o["value"]?.ToString().Trim() == "PHYSICALLY CHALLENGED PERSON") ?? false;
                if (!hasPhysicallyChallengedOption)
                {
                    _logger.LogError($"PHYSICALLY CHALLENGED PERSON option not found in PensionType for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "PHYSICALLY CHALLENGED PERSON option not found." });
                }

                // Get additionalFields for PHYSICALLY CHALLENGED PERSON
                var additionalFields = pensionTypeField["additionalFields"]?["PHYSICALLY CHALLENGED PERSON"]?.ToObject<JArray>();
                if (additionalFields == null)
                {
                    _logger.LogError($"No additionalFields for PHYSICALLY CHALLENGED PERSON in Serviceid: {serviceId}");
                    return Json(new { status = false, message = "No additional fields for PHYSICALLY CHALLENGED PERSON." });
                }

                // Find KindOfDisability field
                var kindOfDisabilityField = additionalFields.FirstOrDefault(f => f["name"]?.ToString() == "KindOfDisability");
                if (kindOfDisabilityField == null)
                {
                    _logger.LogError($"KindOfDisability field not found in PHYSICALLY CHALLENGED PERSON additionalFields for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "KindOfDisability field not found." });
                }

                // Verify TEMPORARY option
                bool hasTemporaryOption = (kindOfDisabilityField["options"] as JArray)?
                    .Any(o => o["value"]?.ToString().Trim() == "TEMPORARY") ?? false;
                if (!hasTemporaryOption)
                {
                    _logger.LogError($"TEMPORARY option not found in KindOfDisability for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "TEMPORARY option not found in KindOfDisability." });
                }

                // Get additionalFields for TEMPORARY
                var temporaryAdditionalFields = kindOfDisabilityField["additionalFields"]?["TEMPORARY"]?.ToObject<JArray>();
                if (temporaryAdditionalFields == null)
                {
                    _logger.LogError($"No additionalFields for TEMPORARY in KindOfDisability for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "No additional fields for TEMPORARY in KindOfDisability." });
                }

                // Extract fields from PHYSICALLY CHALLENGED PERSON additionalFields
                var udidCardNumberField = additionalFields.FirstOrDefault(f => f["name"]?.ToString() == "UdidCardNumber");
                var udidCardIssueDateField = additionalFields.FirstOrDefault(f => f["name"]?.ToString() == "UdidCardIssueDate");
                var percentageOfDisabilityField = additionalFields.FirstOrDefault(f => f["name"]?.ToString() == "PercentageOfDisability");
                var ifTemporaryDisabilityUdidCardValidUptoField = temporaryAdditionalFields
                    .FirstOrDefault(f => f["name"]?.ToString() == "IfTemporaryDisabilityUdidCardValidUpto");

                // Find Documents section
                var documentsSection = formElementObj.FirstOrDefault(s => s["section"]?.ToString() == "Documents");
                if (documentsSection == null)
                {
                    _logger.LogError($"Documents section not found in FormElement for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "Documents section not found." });
                }

                // Find UdidCard field in Documents section
                var documentFieldsArray = documentsSection["fields"] as JArray;
                if (documentFieldsArray == null)
                {
                    _logger.LogError($"No fields found in Documents section for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "No fields found in Documents section." });
                }

                var udidCardField = documentFieldsArray.FirstOrDefault(f => f["name"]?.ToString() == "UdidCard");
                if (udidCardField == null)
                {
                    _logger.LogError($"UdidCard field not found in Documents section for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "UdidCard field not found." });
                }

                // Verify UdidCard is dependent on KindOfDisability with TEMPORARY
                bool isDependentEnclosure = udidCardField["isDependentEnclosure"]?.ToObject<bool>() ?? false;
                var dependentField = udidCardField["dependentField"]?.ToString();
                var dependentValues = udidCardField["dependentValues"]?.ToObject<string[]>();
                if (!isDependentEnclosure || dependentField != "KindOfDisability" || dependentValues == null || !dependentValues.Contains("TEMPORARY"))
                {
                    _logger.LogError($"UdidCard is not correctly configured as a dependent enclosure for KindOfDisability with TEMPORARY for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "UdidCard is not correctly configured as a dependent enclosure." });
                }

                // Validate required fields
                if (udidCardNumberField == null || udidCardIssueDateField == null ||
                    percentageOfDisabilityField == null || ifTemporaryDisabilityUdidCardValidUptoField == null ||
                    udidCardField == null)
                {
                    _logger.LogError($"One or more required fields (UdidCardNumber, UdidCardIssueDate, PercentageOfDisability, IfTemporaryDisabilityUdidCardValidUpto, UdidCard) not found for Serviceid: {serviceId}");
                    return Json(new { status = false, message = "One or more required fields not found in form elements." });
                }

                // Return the required field definitions
                return Json(new
                {
                    status = true,
                    data = new
                    {
                        UdidCardNumber = udidCardNumberField,
                        UdidCardIssueDate = udidCardIssueDateField,
                        PercentageOfDisability = percentageOfDisabilityField,
                        kindOfDisabilityField = kindOfDisabilityField,
                        IfTemporaryDisabilityUdidCardValidUpto = ifTemporaryDisabilityUdidCardValidUptoField,
                        UdidCard = udidCardField
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error processing FormElement for Serviceid: {serviceId}, Referencenumber: {referenceNumber}");
                return Json(new { status = false, message = "An error occurred while processing the request." });
            }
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
        public async Task<IActionResult> CheckSubmissionLimit([FromQuery] string userId, [FromQuery] int serviceId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(userId))
                {
                    return BadRequest(new { status = false, message = "Invalid user ID." });
                }

                var user = dbcontext.Users.FirstOrDefault(u => u.Userid.ToString() == userId);
                if (user!.Usertype == "Kios Operator")
                {
                    return Ok(new { status = true, canSubmit = true });
                }

                if (serviceId <= 0)
                {
                    return BadRequest(new { status = false, message = "Invalid service ID." });
                }

                if (!int.TryParse(userId, out int citizenId))
                {
                    return BadRequest(new { status = false, message = "User ID must be a valid number." });
                }

                // Fetch SubmissionLimitConfig
                var service = await dbcontext.Services
                    .AsNoTracking()
                    .Where(s => s.Serviceid == serviceId)
                    .Select(s => new { s.Submissionlimitconfig })
                    .FirstOrDefaultAsync();

                if (service == null)
                {
                    return NotFound(new { status = false, message = "Service not found." });
                }

                // Parse SubmissionLimitConfig
                dynamic config;
                try
                {
                    config = JsonConvert.DeserializeObject(service.Submissionlimitconfig!)
                             ?? new { isLimited = false, limits = new List<object>() };
                }
                catch (JsonException)
                {
                    return Ok(new { status = true, canSubmit = true });
                }

                if (!(bool)config.isLimited)
                {
                    return Ok(new { status = true, canSubmit = true });
                }

                // Fetch all submissions for this citizen & service (do this once)
                var submissions = await dbcontext.CitizenApplications
                    .AsNoTracking()
                    .Where(s => s.Serviceid == serviceId && s.CitizenId == citizenId)
                    .Select(s => new { s.CreatedAt })
                    .ToListAsync();

                var format = "dd MMM yyyy hh:mm:ss tt";
                var provider = CultureInfo.InvariantCulture;

                // Parse all submission dates once
                var parsedDates = submissions
                    .Select(s =>
                    {
                        DateTime.TryParseExact(s.CreatedAt, format, provider, DateTimeStyles.None, out DateTime dt);
                        return dt;
                    })
                    .Where(dt => dt != default)
                    .ToList();

                // Handle new format (array of limits)
                var limits = config.limits as JArray ?? config.limits as IEnumerable<dynamic>;

                // Fallback: old single-rule format
                if (limits == null && config.limitType != null)
                {
                    limits = new List<dynamic>
                {
                    new { limitType = config.limitType.ToString(), limitCount = (int)config.limitCount }
                };
                }

                if (limits == null || !limits.Any())
                {
                    return Ok(new { status = true, canSubmit = true });
                }

                var breachedLimits = new List<object>();
                bool overallCanSubmit = true;

                foreach (var rule in limits)
                {
                    string limitType = rule.limitType?.ToString()!;
                    int limitCount = rule.limitCount != null ? (int)rule.limitCount : 0;

                    if (string.IsNullOrEmpty(limitType) || !new[] { "All Time", "Yearly", "Monthly", "Weekly", "Daily" }.Contains(limitType))
                    {
                        continue; // Skip invalid rules, or return BadRequest if you prefer strictness
                    }

                    if (limitCount <= 0)
                    {
                        continue;
                    }

                    // Define date range
                    DateTime? startDate = null;
                    var now = DateTime.Now;

                    switch (limitType)
                    {
                        case "Yearly":
                            startDate = new DateTime(now.Year, 1, 1);
                            break;
                        case "Monthly":
                            startDate = new DateTime(now.Year, now.Month, 1);
                            break;
                        case "Weekly":
                            startDate = now.AddDays(-(int)now.DayOfWeek);
                            break;
                        case "Daily":
                            startDate = now.Date;
                            break;
                    }

                    // Count submissions
                    int submissionCount = limitType == "All Time"
                        ? parsedDates.Count
                        : parsedDates.Count(dt => dt >= startDate!.Value);

                    bool ruleCanSubmit = submissionCount < limitCount;

                    if (!ruleCanSubmit)
                    {
                        overallCanSubmit = false;
                        breachedLimits.Add(new
                        {
                            limitType,
                            limitCount,
                            currentCount = submissionCount
                        });
                    }
                }

                if (!overallCanSubmit)
                {
                    return Ok(new
                    {
                        status = true,
                        canSubmit = false,
                        message = "Submission limit exceeded for one or more rules.",
                        breachedLimits
                    });
                }

                return Ok(new { status = true, canSubmit = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { status = false, message = $"Error checking submission limit: {ex.Message}" });
            }
        }

    }
}