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

        // Requires: using Newtonsoft.Json.Linq;  (for JObject, used by service_specific_counts parsing below)
        //
        // DTOs matching the FIXED-shape jsonb columns in dashboard_statistics
        // (main_counts, legacy_counts, corrigendum_counts, correction_counts,
        // withheld_counts — same keys for every service/row). service_specific_counts
        // is intentionally NOT modeled as a DTO here since its shape varies by
        // service (see JObject.Parse usage further down).
        // Keys must match exactly what refresh_dashboard_statistics_row() writes.

        // ═══════════════════════════════════════════════════════════════════════
        // DTO for search_withheld_applications_for_officer result set.
        // Column names must match the RETURNS TABLE signature exactly.
        // ═══════════════════════════════════════════════════════════════════════
        public class WithheldApplicationSearchDto
        {
            [Column("totalrecords")] public long Totalrecords { get; set; }
            [Column("withheld_id")] public long WithheldId { get; set; }  // ✅ ADDED
            [Column("sno")] public long Sno { get; set; }
            [Column("referencenumber")] public string? Referencenumber { get; set; }
            [Column("applicantname")] public string? Applicantname { get; set; }
            [Column("withheldtype")] public string? Withheldtype { get; set; }
            [Column("withheldreason")] public string? Withheldreason { get; set; }
            [Column("divisionname")] public string? Divisionname { get; set; }
            [Column("districtname")] public string? Districtname { get; set; }
            [Column("tehsilname")] public string? Tehsilname { get; set; }
            [Column("iswithheld")] public bool? Iswithheld { get; set; }
        }

        // ═══════════════════════════════════════════════════════════════════════
        // GET: /Officer/GetWithheldApplications
        // ═══════════════════════════════════════════════════════════════════════
        [HttpGet]
        public async Task<IActionResult> GetWithheldApplications(string serviceId, string type, int pageIndex = 0, int pageSize = 10, string? searchQuery = null)
        {
            var officer = GetOfficerDetails();
            if (officer == null)
                return Unauthorized(new { error = "Officer authentication failed." });
            if (string.IsNullOrEmpty(serviceId) || !int.TryParse(serviceId, out int parsedServiceId))
                return BadRequest(new { error = "Invalid Serviceid" });
            if (string.IsNullOrEmpty(type))
                return BadRequest(new { error = "Type parameter is required" });

            string officerRole = officer.Role ?? "";
            string accessLevel = officer.AccessLevel ?? "State";
            int? accessCode = officer.AccessCode;
            int? divisionCode = officer.AccessLevel == "Division" ? officer.AccessCode :
                (officer.AccessLevel == "District" || officer.AccessLevel == "Tehsil") ?
                dbcontext.District
                .Where(d => d.Districtid == officer.AccessCode)
                .Select(d => (int?)d.Division)
                .FirstOrDefault() : null;

            var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == parsedServiceId);
            var serviceLocation = ResolveServiceLocationFields(service?.Formelement);
            bool serviceHasDistrict = serviceLocation.HasDistrict;
            bool serviceHasChildLocation = serviceLocation.HasChildLocation;
            string childLocationHeader = serviceLocation.ChildLocationHeader;

            var columns = new List<dynamic>
    {
        new { accessorKey = "sno",             header = "S.No" },
        new { accessorKey = "referenceNumber", header = "Reference Number" },
        new { accessorKey = "applicantName",   header = "Applicant Name" },
        new { accessorKey = "withheldType",    header = "Withheld Type" },
        new { accessorKey = "withheldReason",  header = "Withheld Reason" }
    };
            if (officer.AccessLevel == "State")
            {
                columns.Insert(1, new { accessorKey = "divisionName", header = "Division Name" });
                if (serviceHasDistrict)
                    columns.Insert(2, new { accessorKey = "districtName", header = "District Name" });
            }
            else if (officer.AccessLevel == "Division")
            {
                if (serviceHasDistrict)
                    columns.Insert(1, new { accessorKey = "districtName", header = "District Name" });
                if (serviceHasChildLocation)
                    columns.Insert(2, new { accessorKey = "tehsilName", header = childLocationHeader });
            }
            else if (officer.AccessLevel == "District")
            {
                if (serviceHasChildLocation)
                    columns.Insert(1, new { accessorKey = "tehsilName", header = childLocationHeader });
            }
            columns.Add(new { accessorKey = "isWithheld", header = "Is Withheld" });

            List<dynamic> data = new();
            int totalRecords = 0;

            try
            {
                // ═══════════════════════════════════════════════════════════════
                // BRANCH 1: SEARCH
                // ═══════════════════════════════════════════════════════════════
                if (!string.IsNullOrEmpty(searchQuery))
                {
                    var searchParameters = new[]
                    {
                new NpgsqlParameter("@p_service_id",    NpgsqlDbType.Integer) { Value = parsedServiceId },
                new NpgsqlParameter("@p_type",          NpgsqlDbType.Varchar) { Value = type },
                new NpgsqlParameter("@p_officer_role",  NpgsqlDbType.Varchar) { Value = (object?)officerRole ?? DBNull.Value },
                new NpgsqlParameter("@p_access_level",  NpgsqlDbType.Varchar) { Value = (object?)accessLevel ?? DBNull.Value },
                new NpgsqlParameter("@p_access_code",   NpgsqlDbType.Integer) { Value = (object?)accessCode   ?? DBNull.Value },
                new NpgsqlParameter("@p_division_code", NpgsqlDbType.Integer) { Value = (object?)divisionCode ?? DBNull.Value },
                new NpgsqlParameter("@p_page_index",    NpgsqlDbType.Integer) { Value = pageIndex },
                new NpgsqlParameter("@p_page_size",     NpgsqlDbType.Integer) { Value = pageSize },
                new NpgsqlParameter("@p_search_query",  NpgsqlDbType.Varchar) { Value = searchQuery }
            };
                    var result = await dbcontext.Database
                        .SqlQueryRaw<WithheldApplicationSearchDto>(
                            "SELECT * FROM search_withheld_applications_for_officer(@p_service_id, @p_type, @p_officer_role, @p_access_level, @p_access_code, @p_division_code, @p_page_index, @p_page_size, @p_search_query)",
                            searchParameters)
                        .ToListAsync();

                    totalRecords = result.Count > 0 ? (int)result[0].Totalrecords : 0;

                    var pageRefNumbers = result.Select(r => r.Referencenumber).Where(r => !string.IsNullOrEmpty(r)).Distinct().ToList();
                    var withheldWorkflows = dbcontext.WithheldApplications
                        .Where(w => pageRefNumbers.Contains(w.Referencenumber) && w.Serviceid == parsedServiceId)
                        .AsEnumerable()
                        .GroupBy(w => w.Referencenumber)
                        .ToDictionary(g => g.Key, g => (g.FirstOrDefault(wa => IsWithheldRecordActive(wa)) ?? g.LastOrDefault())?.Workflow ?? "[]");

                    data = result.Select(r =>
                    {
                        dynamic obj = new ExpandoObject();
                        var app = (IDictionary<string, object>)obj;
                        app["withheldId"] = r.WithheldId;
                        app["sno"] = r.Sno;
                        app["referenceNumber"] = r.Referencenumber!;
                        if (officer.AccessLevel == "State")
                        {
                            app["divisionName"] = r.Divisionname ?? "N/A";
                            if (serviceHasDistrict) app["districtName"] = r.Districtname ?? "N/A";
                        }
                        else if (officer.AccessLevel == "Division")
                        {
                            if (serviceHasDistrict) app["districtName"] = r.Districtname ?? "N/A";
                            if (serviceHasChildLocation) app["tehsilName"] = r.Tehsilname ?? "N/A";
                        }
                        else if (officer.AccessLevel == "District")
                        {
                            if (serviceHasChildLocation) app["tehsilName"] = r.Tehsilname ?? "N/A";
                        }
                        app["applicantName"] = r.Applicantname ?? "N/A";
                        app["withheldType"] = r.Withheldtype!;
                        app["withheldReason"] = r.Withheldreason!;
                        app["isWithheld"] = r.Iswithheld.HasValue ? (r.Iswithheld.Value ? "YES" : "NO") : "N/A";

                        bool canPull = false;
                        if (!string.IsNullOrEmpty(r.Referencenumber) && withheldWorkflows.TryGetValue(r.Referencenumber, out var wfJson))
                        {
                            try
                            {
                                var wfArray = JArray.Parse(wfJson);
                                var currentOfficerNode = wfArray.FirstOrDefault(o => o["designation"]?.ToString() == officerRole);
                                if (currentOfficerNode != null)
                                {
                                    var canPullToken = currentOfficerNode["canPull"];
                                    if (canPullToken != null)
                                    {
                                        if (canPullToken.Type == JTokenType.Boolean)
                                            canPull = (bool)canPullToken;
                                        else if (canPullToken.Type == JTokenType.String)
                                            bool.TryParse(canPullToken.ToString(), out canPull);
                                    }
                                }
                            }
                            catch { }
                        }

                        var actions = new List<dynamic>();
                        bool isForwardedOrReturned = type.Contains("forwarded", StringComparison.OrdinalIgnoreCase) ||
                                                     type.Contains("returned", StringComparison.OrdinalIgnoreCase);

                        // ★ FIX: Added Pull and View independently so both can show up
                        if (isForwardedOrReturned && canPull)
                        {
                            actions.Add(new { type = "Pull", tooltip = "Pull Withheld Application Back", color = "#10B981", actionFunction = "pullWithheldApplication" });
                        }

                        actions.Add(new { type = "View", tooltip = "View", color = "#10B981", actionFunction = "handleViewWithheldApplication" });

                        app["customActions"] = actions;
                        return obj;
                    }).ToList();
                }
                // ═══════════════════════════════════════════════════════════════
                // BRANCH 2: No search
                // ═══════════════════════════════════════════════════════════════
                else
                {
                    var parameters = new[]
                    {
                new NpgsqlParameter("@p_service_id",    NpgsqlDbType.Integer) { Value = parsedServiceId },
                new NpgsqlParameter("@p_type",          NpgsqlDbType.Varchar) { Value = type },
                new NpgsqlParameter("@p_officer_role",  NpgsqlDbType.Varchar) { Value = (object?)officerRole ?? DBNull.Value },
                new NpgsqlParameter("@p_access_level",  NpgsqlDbType.Varchar) { Value = (object?)accessLevel ?? DBNull.Value },
                new NpgsqlParameter("@p_access_code",   NpgsqlDbType.Integer) { Value = (object?)accessCode   ?? DBNull.Value },
                new NpgsqlParameter("@p_division_code", NpgsqlDbType.Integer) { Value = (object?)divisionCode ?? DBNull.Value },
                new NpgsqlParameter("@p_page_index",    NpgsqlDbType.Integer) { Value = pageIndex },
                new NpgsqlParameter("@p_page_size",     NpgsqlDbType.Integer) { Value = pageSize }
            };
                    var result = await dbcontext.Database
                        .SqlQueryRaw<WithheldApplicationResult>(
                            "SELECT * FROM get_withheld_applications(@p_service_id, @p_type, @p_officer_role, @p_page_index, @p_page_size, @p_access_level, @p_access_code, @p_division_code)",
                            parameters)
                        .ToListAsync();

                    totalRecords = result.Count > 0 ? (int)(result[0].TotalRecords ?? 0) : 0;

                    var pageRefNumbers = result.Select(r => r.Referencenumber).Where(r => !string.IsNullOrEmpty(r)).Distinct().ToList();
                    var withheldWorkflows = dbcontext.WithheldApplications
                        .Where(w => pageRefNumbers.Contains(w.Referencenumber) && w.Serviceid == parsedServiceId)
                        .AsEnumerable()
                        .GroupBy(w => w.Referencenumber)
                        .ToDictionary(g => g.Key, g => (g.FirstOrDefault(wa => IsWithheldRecordActive(wa)) ?? g.LastOrDefault())?.Workflow ?? "[]");

                    data = result.Select(r =>
                    {
                        dynamic obj = new ExpandoObject();
                        var app = (IDictionary<string, object>)obj;
                        app["withheldId"] = r.WithheldId;
                        app["sno"] = r.Sno;
                        app["referenceNumber"] = r.Referencenumber!;
                        if (officer.AccessLevel == "State")
                        {
                            app["divisionName"] = r.Divisionname ?? "N/A";
                            if (serviceHasDistrict) app["districtName"] = r.Districtname ?? "N/A";
                        }
                        else if (officer.AccessLevel == "Division")
                        {
                            if (serviceHasDistrict) app["districtName"] = r.Districtname ?? "N/A";
                            if (serviceHasChildLocation) app["tehsilName"] = r.Tehsilname ?? "N/A";
                        }
                        else if (officer.AccessLevel == "District")
                        {
                            if (serviceHasChildLocation) app["tehsilName"] = r.Tehsilname ?? "N/A";
                        }
                        app["applicantName"] = r.ApplicantName ?? "N/A";
                        app["withheldType"] = r.WithheldType!;
                        app["withheldReason"] = r.WithheldReason!;
                        app["isWithheld"] = r.Iswithheld.HasValue ? (r.Iswithheld.Value ? "YES" : "NO") : "N/A";

                        bool canPull = false;
                        if (!string.IsNullOrEmpty(r.Referencenumber) && withheldWorkflows.TryGetValue(r.Referencenumber, out var wfJson))
                        {
                            try
                            {
                                var wfArray = JArray.Parse(wfJson);
                                var currentOfficerNode = wfArray.FirstOrDefault(o => o["designation"]?.ToString() == officerRole);
                                if (currentOfficerNode != null)
                                {
                                    var canPullToken = currentOfficerNode["canPull"];
                                    if (canPullToken != null)
                                    {
                                        if (canPullToken.Type == JTokenType.Boolean)
                                            canPull = (bool)canPullToken;
                                        else if (canPullToken.Type == JTokenType.String)
                                            bool.TryParse(canPullToken.ToString(), out canPull);
                                    }
                                }
                            }
                            catch { }
                        }

                        var actions = new List<dynamic>();
                        bool isForwardedOrReturned = type.Contains("forwarded", StringComparison.OrdinalIgnoreCase) ||
                                                     type.Contains("returned", StringComparison.OrdinalIgnoreCase);

                        // ★ FIX: Added Pull and View independently so both can show up
                        if (isForwardedOrReturned && canPull)
                        {
                            actions.Add(new { type = "Pull", tooltip = "Pull Withheld Application Back", color = "#10B981", actionFunction = "pullWithheldApplication" });
                        }

                        actions.Add(new { type = "View", tooltip = "View", color = "#10B981", actionFunction = "handleViewWithheldApplication" });

                        app["customActions"] = actions;
                        return obj;
                    }).ToList();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing GetWithheldApplications");
                return StatusCode(500, new { error = "An error occurred while fetching withheld applications" });
            }
            return Json(new { columns, data, totalRecords });
        }

        // Define a model for the stored procedure result set
        public class WithheldApplicationResult
        {
            [Column("totalrecords")] public long? TotalRecords { get; set; }
            [Column("withheld_id")] public long WithheldId { get; set; }   // ← the fix
            [Column("sno")] public long Sno { get; set; }
            [Column("referencenumber")] public string? Referencenumber { get; set; }
            [Column("applicantname")] public string? ApplicantName { get; set; }
            [Column("withheldtype")] public string? WithheldType { get; set; }
            [Column("withheldreason")] public string? WithheldReason { get; set; }
            [Column("iswithheld")] public bool? Iswithheld { get; set; }
            [Column("divisionname")] public string? Divisionname { get; set; }
            [Column("districtname")] public string? Districtname { get; set; }
            [Column("tehsilname")] public string? Tehsilname { get; set; }
        }

        public class WithheldDetailedReportDto
        {
            public string? Districtname { get; set; }
            public string? Tswofficename { get; set; }
            public string? Application_status { get; set; }
            public string? Application_pending_with { get; set; }
            public string? Referencenumber { get; set; }
            public string? Applicant_name { get; set; }
            public string? Parentage { get; set; }
            public string? Date_of_birth { get; set; }
            public string? Mobile_number { get; set; }
            public string? Account_number { get; set; }
            public string? Ifsc_code { get; set; }
            public string? Bank_name { get; set; }
            public string? Branch_name { get; set; }
            public string? Submission_date { get; set; }   // Maps to creation date
            public string? Approved_date { get; set; }     // Maps to approved date in workflow
            public string? Iswithheld { get; set; }
            public string? Withheldtype { get; set; }
            public string? Withheldreason { get; set; }
            public long Totalcount { get; set; }
        }
    }
}
