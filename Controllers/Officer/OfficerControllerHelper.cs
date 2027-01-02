using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using iText.Forms.Form.Element;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using iText.Kernel.Pdf.Canvas.Parser.Data;
using iText.Kernel.Pdf.Canvas.Parser.Listener;
using iText.Signatures;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;
using ServicesEntity = SahayataNidhi.Models.Entities.Services;
using Path = System.IO.Path;
using System.Threading.Tasks.Dataflow;
using System.Reflection;
using System.IO;
using iText.Layout;
using iText.Layout.Element;
using iText.Layout.Properties;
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
using Microsoft.Extensions.Primitives;
using Formatting = Newtonsoft.Json.Formatting;
using Microsoft.AspNetCore.Authorization;
using System.Net.Http.Headers;


namespace SahayataNidhi.Controllers.Officer
{
    public partial class OfficerController : Controller
    {

        // === Endpoints =============================================================
        [HttpGet]
        public IActionResult GetCertificateDetails()
        {
            var officer = GetOfficerDetails();
            try
            {
                var certificateDetails = dbcontext.Certificates
                    .Where(ce => ce.Officerid == officer.UserId)
                    .Select(c => new
                    {
                        serial_number = BitConverter.ToString(c.Serialnumber!).Replace("-", ""),
                        certifying_authority = c.Certifiyingauthority,
                        expiration_date = c.Expirationdate
                    })
                    .FirstOrDefault();

                _logger.LogInformation($"-------Certificate Details: {JsonConvert.SerializeObject(certificateDetails)}-------------------------------");

                if (certificateDetails == null)
                {
                    return NotFound(new { success = false, message = "No certificate found for this officer." });
                }

                return Json(new
                {
                    success = true,
                    certificateDetails
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching certificate details for User ID: {UserId}", officer?.UserId);
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // === Location, area and access-level helpers ===============================
        public string GetDistrictName(int districtId) => _referenceData.GetDistrictName(districtId);

        public string GetTehsilName(int tehsilId) => _referenceData.GetTehsilName(tehsilId);

        public int GetCountPerDistrict(int districtId, int serviceId)
                    => _applicationCounter.NextCount(districtId, serviceId, "Corrigendum");

        public string GetOfficerArea(string accessLevel, dynamic formDetails) => _referenceData.GetOfficerArea(accessLevel, formDetails);

        // BUG FIX: this used to short-circuit the "Division" case as
        // `accessCode == 1 ? "Jammu" : "Kashmir"`, treating the district id
        // itself as the division flag - wrong for any district id other than 1.
        // Delegating to the shared implementation, which looks up the district
        // and reads its actual Division field (see ReferenceDataService).
        public string GetOfficerAreaForHistory(string accessLevel, int? accessCode) => _referenceData.GetOfficerAreaForHistory(accessLevel, accessCode);

        private async Task<StatusCountsSnapshot> GetOrCreateSnapshotForOfficer(
            int serviceId, string accessLevel, int accessCode, int divisionCode,
            string takenBy, string dataType)
        {
            var existing = await dbcontext.StatusCountsSnapshot
                .FirstOrDefaultAsync(s =>
                    s.PServiceId == serviceId &&
                    s.PAccessLevel == accessLevel &&
                    s.PAccessCode == accessCode &&
                    s.PDivisionCode == divisionCode &&
                    s.PTakenBy == takenBy &&
                    s.PDataType == dataType);

            if (existing != null) return existing;

            var snap = new StatusCountsSnapshot
            {
                CapturedAt = DateTime.UtcNow,
                PAccessLevel = accessLevel,
                PAccessCode = accessCode,
                PServiceId = serviceId,
                PTakenBy = takenBy,
                PDivisionCode = divisionCode,
                PDataType = dataType,
                // all counts default to 0
            };
            dbcontext.StatusCountsSnapshot.Add(snap);
            return snap;
        }

        private int GetAccessCodeForLevel(string accessLevel, JObject formDetailsObj)
        {
            if (accessLevel == "Tehsil")
            {
                string? val = GetFormFieldValue(formDetailsObj, "Tehsil");
                if (!string.IsNullOrEmpty(val) && int.TryParse(val, out int id)) return id;
            }
            else if (accessLevel == "District")
            {
                string? val = GetFormFieldValue(formDetailsObj, "District");
                if (!string.IsNullOrEmpty(val) && int.TryParse(val, out int id)) return id;
            }
            return 0;
        }

        private int GetDivisionForLevelAndCode(string accessLevel, int accessCode)
        {
            if (accessLevel == "Tehsil")
            {
                var tehsil = dbcontext.Tehsil.FirstOrDefault(t => t.Tehsilid == accessCode);
                if (tehsil != null)
                {
                    var district = dbcontext.District.FirstOrDefault(d => d.Districtid == tehsil.Districtid);
                    return district?.Division ?? 0;
                }
            }
            else if (accessLevel == "District")
            {
                var district = dbcontext.District.FirstOrDefault(d => d.Districtid == accessCode);
                return district?.Division ?? 0;
            }
            else if (accessLevel == "Division")
            {
                return accessCode;
            }
            return 0;
        }

        private static DateTime? SafeParseDate(string? dateString)
        {
            if (string.IsNullOrWhiteSpace(dateString))
                return null;

            dateString = dateString.Trim();

            // List of formats to try
            var formats = new[]
            {
                "dd MMM yyyy hh:mm:ss tt",     // 18 Dec 2025 02:13:25 PM
                "dd-MM-yyyy HH:mm:ss",         // 01-01-2025 14:13:25
                "dd-MM-yyyy hh:mm:ss tt",      // 01-01-2025 02:13:25 PM
                "dd/MM/yyyy HH:mm:ss",         // 01/01/2025 14:13:25
                "yyyy-MM-dd HH:mm:ss",         // 2025-01-01 14:13:25
                "dd MMM yyyy HH:mm:ss",        // 18 Dec 2025 14:13:25
            };

            if (DateTime.TryParseExact(
                    dateString,
                    formats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime parsed))
            {
                return parsed;
            }

            // Fallback: let .NET try its best
            if (DateTime.TryParse(dateString, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                return parsed;
            }

            return null;
        }

        /// <summary>
        /// Parses a service's Formelement JSON to determine its location hierarchy.
        /// Looks at the "Location" section (or any section) for select fields named
        /// District and its direct child (a select whose valueDependentOn is "District",
        /// or the location select that is not the District field). The child's label is
        /// used to build the dynamic column header (e.g. "Tehsil Name", "Block Name").
        /// </summary>
        private ServiceLocationFields ResolveServiceLocationFields(string? formElementJson)
        {
            var result = new ServiceLocationFields();

            if (string.IsNullOrWhiteSpace(formElementJson))
                return result;

            try
            {
                var sections = JArray.Parse(formElementJson);

                // Only examine the Location section — address sections (Present/Permanent
                // Address) also contain Tehsil/Block fields that reflect the *applicant's*
                // address, not the officer's operational area level.
                var locationSection = sections.FirstOrDefault(s =>
                    (s["section"]?.ToString() ?? "").Equals("Location", StringComparison.OrdinalIgnoreCase));

                var fields = locationSection?["fields"] as JArray;
                if (fields == null)
                    return result;

                foreach (var field in fields)
                {
                    var type = field?["type"]?.ToString();
                    if (type != "select")
                        continue;

                    var name = field?["name"]?.ToString() ?? "";
                    var label = field?["label"]?.ToString() ?? "";
                    var valueDependentOn = field?["valueDependentOn"]?.ToString() ?? "";
                    var dependentOn = field?["dependentOn"]?.ToString() ?? "";

                    bool isDistrict = name.Equals("District", StringComparison.OrdinalIgnoreCase)
                                      || name.IndexOf("District", StringComparison.OrdinalIgnoreCase) >= 0;

                    bool dependsOnDistrict = valueDependentOn.Equals("District", StringComparison.OrdinalIgnoreCase)
                                             || dependentOn.Equals("District", StringComparison.OrdinalIgnoreCase);

                    bool isChildLocation = !isDistrict && dependsOnDistrict;

                    if (isDistrict)
                        result.HasDistrict = true;

                    if (isChildLocation)
                    {
                        result.HasChildLocation = true;
                        result.ChildLocationHeader = BuildChildLocationHeader(name, label);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to resolve service location fields from form element.");
            }

            return result;
        }

        private static string BuildChildLocationHeader(string name, string label)
        {
            // Prefer the field's own label (e.g. "Tehsil Social Welfare Office (TSWO)")
            // trimmed of office-like suffixes, otherwise derive from the field name.
            if (!string.IsNullOrWhiteSpace(label))
            {
                // Use the base location word for a clean column header.
                foreach (var token in new[] { "Tehsil", "Block", "Muncipality", "Municipality", "Halqa", "Ward", "Village" })
                {
                    if (label.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        return token + " Name";
                }
            }
            if (!string.IsNullOrWhiteSpace(name))
            {
                foreach (var token in new[] { "Tehsil", "Block", "Muncipality", "Municipality", "Halqa", "Ward", "Village" })
                {
                    if (name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        return token + " Name";
                }
            }
            return "Tehsil Name";
        }

        public IActionResult GetPoolSanctionBatchLimit(string serviceId)
        {
            const int DefaultLimit = 5;

            if (string.IsNullOrWhiteSpace(serviceId) || !int.TryParse(serviceId, out var id))
                return Json(new { status = false, message = "Invalid serviceId" });

            var json = dbcontext.Services
                .AsNoTracking()
                .Where(s => s.Serviceid == id)
                .Select(s => s.Submissionlimitconfig)
                .FirstOrDefault();

            if (string.IsNullOrWhiteSpace(json) || json.Trim() == "null")
                return OkLimit(id, DefaultLimit);

            try
            {
                var root = JObject.Parse(json);

                // JObject.Parse("null") returns null, so guard for it explicitly.
                var tok = root?["poolSanctionBatchLimit"];
                if (tok != null && tok.Type != JTokenType.Null)
                {
                    // Value<int?>() handles Integer, Float (10.0), and numeric strings.
                    var v = tok.ToObject<int?>();
                    if (v is int iv && iv > 0)
                        return OkLimit(id, iv);
                }
            }
            catch (Newtonsoft.Json.JsonException)
            {
                // malformed JSON → fall through to default
            }

            return OkLimit(id, DefaultLimit);

            IActionResult OkLimit(int sid, int limit) =>
                Json(new { status = true, serviceId = sid, poolSanctionBatchLimit = limit });
        }

        // === Form field lookup and value formatting ================================
        public static string FormatKey(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            return Regex.Replace(input, "(?<!^)([A-Z])", " $1");
        }

        private static string? GetFormFieldValue(JObject formDetailsObj, string fieldName)
        {
            foreach (var section in formDetailsObj.Properties())
            {
                if (section.Value is JArray fieldsArray)
                {
                    foreach (JObject field in fieldsArray)
                    {
                        var name = field["name"]?.ToString();
                        if (name == fieldName)
                        {
                            return field["value"]?.ToString()
                                ?? field["File"]?.ToString()
                                ?? field["Enclosure"]?.ToString();
                        }
                    }
                }
            }

            return null;
        }

        public string GetFieldValue(string fieldName, dynamic data) => _referenceData.GetFieldValue(fieldName, data);

        private dynamic GetFormattedValue(dynamic item, JObject data)
        {
            if (item == null)
                return new { Label = "[No Label]", Value = "[Item is null]" };

            string label = item.label?.ToString() ?? "[No Label]";
            string fmt = item.transformString?.ToString() ?? "{0}";

            if (!Regex.IsMatch(fmt, @"\{\d+\}"))
                return new { Label = label, Value = fmt };

            var rawValues = (item.selectedFields as IEnumerable<object> ?? Enumerable.Empty<object>())
                .Select(sf =>
                {
                    var name = sf?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(name)) return "";

                    var fieldObj = FormJsonHelper.FindFieldRecursively(data, name);
                    string value = "";

                    if (fieldObj != null)
                    {
                        value = ExtractValueWithSpecials(fieldObj, name);

                        if (DateTime.TryParseExact(value,
                            new[] { "yyyy-MM-dd", "dd MMM yyyy hh:mm:ss tt" },
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None,
                            out DateTime dt))
                        {
                            value = dt.ToString("dd MMM yyyy");
                        }
                    }

                    return string.IsNullOrWhiteSpace(value) ? "" : value;
                })
                .ToList();

            var tokens = Regex.Split(fmt, @"(\{\d+\})").Where(t => !string.IsNullOrEmpty(t)).ToList();
            var outputParts = new List<string>();
            string literalAccumulator = "";

            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];

                if (Regex.IsMatch(token, @"^\{\d+\}$"))
                {
                    var indexStr = token.Substring(1, token.Length - 2);
                    if (int.TryParse(indexStr, out int index) && index < rawValues.Count && !string.IsNullOrWhiteSpace(rawValues[index]))
                    {
                        outputParts.Add(literalAccumulator);
                        outputParts.Add(rawValues[index]);
                    }
                    literalAccumulator = "";
                }
                else
                {
                    literalAccumulator += token;
                }
            }

            var result = string.Join("", outputParts);
            result = Regex.Replace(result, @",(\s*,)*\s*$", "");
            result = Regex.Replace(result, @"\s*,\s*,", ",").Trim();

            _logger.LogInformation($"---------- Result: {JsonConvert.SerializeObject(result)} --------------------");

            return new { Label = label, Value = result };
        }

        private bool UpdateFieldValueRecursively(JToken token, string fieldName, string newValue)
        {
            _logger.LogInformation($"------------ TOKEN : {token}  FieldName: {fieldName}  NEW Value: {newValue} ------------------");
            if (token is JObject obj)
            {
                if (obj["name"]?.ToString() == fieldName)
                {
                    if (DateTime.TryParse(newValue?.ToString(), out DateTime parsedDate))
                    {
                        obj["value"] = parsedDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        obj["value"] = newValue;
                    }
                    return true;
                }

                foreach (var prop in obj.Properties())
                {
                    if (UpdateFieldValueRecursively(prop.Value, fieldName, newValue))
                        return true;
                }
            }
            else if (token is JArray arr)
            {
                foreach (var el in arr)
                {
                    if (UpdateFieldValueRecursively(el, fieldName, newValue))
                        return true;
                }
            }

            return false;
        }

        private string ExtractValueWithSpecials(JObject fieldObj, string fieldName)
        {
            var tok = fieldObj["value"] ?? fieldObj["File"] ?? fieldObj["Enclosure"];
            if (tok == null) return "";

            var s = tok.ToString();
            if (fieldName.Contains("District", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s, out int did))
                return GetDistrictName(did);

            if (fieldName.Equals("Tehsil", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s, out int tid))
                return dbcontext.Tswotehsil.FirstOrDefault(m => m.Tehsilid == tid)?.Tehsilname ?? "";

            if (fieldName.EndsWith("Tehsil", StringComparison.OrdinalIgnoreCase)
               && int.TryParse(s, out int Tid))
                return dbcontext.Tehsil.FirstOrDefault(m => m.Tehsilid == Tid)?.Tehsilname ?? "";

            if (fieldName.Contains("Muncipality", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s, out int mid))
                return dbcontext.Muncipalities.FirstOrDefault(m => m.Muncipalityid == mid)?.Muncipalityname ?? "";

            if (fieldName.Contains("Block", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s, out int bid))
                return dbcontext.Blocks.FirstOrDefault(m => m.Blockid == bid)?.Blockname ?? "";

            if (fieldName.Contains("Ward", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s, out int wid))
                return dbcontext.Wards.FirstOrDefault(m => m.Wardcode == wid)?.Wardno.ToString() ?? "";

            if (fieldName.Contains("Village", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s, out int vid))
                return dbcontext.Villages.FirstOrDefault(m => m.Villageid == vid)?.Villagename ?? "";

            if (fieldName.Contains("BankName", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s, out int BankId))
                return dbcontext.Bank.FirstOrDefault(b => b.Id == BankId)?.Bankname ?? "Unknown Bank";

            return s;
        }

        /// <summary>
        /// True when a token is null, JSON null, or an empty / whitespace string.
        /// Numbers, booleans, and non-empty strings are considered "present".
        /// </summary>
        private static bool IsEmptyOrMissing(JToken? token)
        {
            if (token == null) return true;
            if (token.Type == JTokenType.Null) return true;
            if (token.Type == JTokenType.String && string.IsNullOrWhiteSpace(token.ToString())) return true;
            return false;
        }

        /// <summary>
        /// Translates a numeric code stored in formdetails into its human-readable name.
        /// Returns null when the field is not a known code field, the value isn't numeric,
        /// or the lookup fails — in which case the caller keeps the raw value.
        /// </summary>
        private static string? TryResolveCodeFieldName(string fieldName, string rawValue, SwdjkContext dbContext)
        {
            if (!int.TryParse(rawValue, out int code)) return null;

            // Top-level TSWO (Location → Tehsil) — uses the TSWO table
            if (string.Equals(fieldName, "Tehsil", StringComparison.OrdinalIgnoreCase))
                return dbContext.Tswotehsil.FirstOrDefault(t => t.Tehsilid == code)?.Tehsilname;

            // Division / Region — 1 = Jammu, 2 = Kashmir
            if (string.Equals(fieldName, "Region", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fieldName, "Division", StringComparison.OrdinalIgnoreCase))
                return code == 1 ? "JAMMU" : code == 2 ? "KASHMIR" : null;

            // District (top-level and Present/Permanent districts)
            if (string.Equals(fieldName, "District", StringComparison.OrdinalIgnoreCase) ||
                fieldName.EndsWith("District", StringComparison.OrdinalIgnoreCase))
                return dbContext.District.FirstOrDefault(d => d.Districtid == code)?.Districtname;

            // Regular tehsil (PresentTehsil, PermanentTehsil)
            if (fieldName.EndsWith("Tehsil", StringComparison.OrdinalIgnoreCase))
                return dbContext.Tehsil.FirstOrDefault(t => t.Tehsilid == code)?.Tehsilname;

            if (fieldName.Contains("Muncipality", StringComparison.OrdinalIgnoreCase))
                return dbContext.Muncipalities.FirstOrDefault(m => m.Muncipalityid == code)?.Muncipalityname;

            if (fieldName.Contains("HalqaPanchayat", StringComparison.OrdinalIgnoreCase))
                return dbContext.Halqapanchayat.FirstOrDefault(h => h.Halqapanchayatid == code)?.Halqapanchayatname;

            if (fieldName.Contains("Block", StringComparison.OrdinalIgnoreCase))
                return dbContext.Blocks.FirstOrDefault(b => b.Blockid == code)?.Blockname;

            if (fieldName.Contains("Ward", StringComparison.OrdinalIgnoreCase))
                return dbContext.Wards.FirstOrDefault(w => w.Wardcode == code)?.Wardno.ToString();

            if (fieldName.Contains("Village", StringComparison.OrdinalIgnoreCase))
                return dbContext.Villages.FirstOrDefault(v => v.Villageid == code)?.Villagename;

            if (string.Equals(fieldName, "BankName", StringComparison.OrdinalIgnoreCase))
                return dbContext.Bank.FirstOrDefault(b => b.Id == code)?.Bankname;

            return null;
        }

        // Replaces every '(' and ')' in string values with '-'.
        // Walks objects and arrays so nested payloads get the same treatment.
        // Numbers, booleans, nulls and dates are returned unchanged.
        private static readonly Regex BracketRegex =
            new Regex(@"[()]", RegexOptions.Compiled);

        private static JToken? NormalizeBrackets(JToken? token)
        {
            if (token == null) return null;

            switch (token.Type)
            {
                case JTokenType.String:
                    var s = token.ToString();
                    if (s.IndexOf('(') < 0 && s.IndexOf(')') < 0) return token;
                    return new JValue(BracketRegex.Replace(s, "-"));

                case JTokenType.Object:
                    var srcObj = (JObject)token;
                    var outObj = new JObject();
                    foreach (var p in srcObj.Properties())
                    {
                        outObj[p.Name] = NormalizeBrackets(p.Value) ?? JValue.CreateNull();
                    }
                    return outObj;

                case JTokenType.Array:
                    var srcArr = (JArray)token;
                    var outArr = new JArray();
                    foreach (var item in srcArr)
                    {
                        outArr.Add(NormalizeBrackets(item) ?? JValue.CreateNull());
                    }
                    return outArr;

                default:
                    return token;   // Integer, Float, Boolean, Date, Null, …
            }
        }

        private static JToken? MapServiceFieldsFromForm(JObject? formDetailsObj, JToken fieldMapping, JArray workflowJson, object entityObject, SwdjkContext dbContext)
        {
            // ── CASE 0: Static value — always include (intentional config)
            if (fieldMapping is JObject staticConfig &&
                staticConfig.ContainsKey("type") &&
                string.Equals(staticConfig["type"]?.ToString(), "static", StringComparison.OrdinalIgnoreCase))
            {
                var staticValue = staticConfig["value"] ?? JToken.FromObject("");
                return NormalizeBrackets(staticValue);
            }

            // ── CASE 1: Leaf node { type, field }
            if (fieldMapping is JObject config && config.ContainsKey("type") && config.ContainsKey("field"))
            {
                string type = config["type"]?.ToString() ?? "";
                string field = config["field"]?.ToString() ?? "";
                string respectiveColumn = config["respectiveColumn"]?.ToString() ?? "";

                JToken? valueToken = null;

                if (type.Equals("column", StringComparison.OrdinalIgnoreCase))
                {
                    var property = entityObject.GetType()
                        .GetProperty(field, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance);

                    if (property != null)
                    {
                        var value = property.GetValue(entityObject);
                        if (value != null)
                        {
                            // Auto-resolve Division / Region codes to names (1 = JAMMU, 2 = KASHMIR)
                            if ((field.Equals("Division", StringComparison.OrdinalIgnoreCase) ||
                                 field.Equals("Region", StringComparison.OrdinalIgnoreCase))
                                && int.TryParse(value.ToString(), out int divCode))
                            {
                                valueToken = divCode == 1 ? "JAMMU"
                                           : divCode == 2 ? "KASHMIR"
                                           : JToken.FromObject(value);
                            }
                            else
                            {
                                valueToken = JToken.FromObject(value);
                            }
                        }
                    }
                }
                else if (type.Equals("json", StringComparison.OrdinalIgnoreCase))
                {
                    if (respectiveColumn.Equals("Workflow", StringComparison.OrdinalIgnoreCase) ||
                        respectiveColumn.Equals("WorkFlow", StringComparison.OrdinalIgnoreCase))
                    {
                        var wf = GetWorkFlowSanctionDetails(workflowJson);
                        if (wf != null)
                        {
                            var prop = wf.GetType().GetProperty(field);
                            if (prop != null)
                            {
                                var val = prop.GetValue(wf);
                                valueToken = val != null ? JToken.FromObject(val) : null;
                            }
                        }
                    }
                    else if (formDetailsObj != null)
                    {
                        var foundField = FormJsonHelper.FindFieldRecursively(formDetailsObj, field);
                        var rawValue = foundField?["value"];

                        if (!IsEmptyOrMissing(rawValue))
                        {
                            // Try to translate known code fields (District, Tehsil, Block, Village, …) into names
                            var resolved = TryResolveCodeFieldName(field, rawValue!.ToString(), dbContext);
                            valueToken = resolved != null ? JToken.FromObject(resolved) : rawValue;
                        }
                    }
                }
                else if (type.Equals("lookup", StringComparison.OrdinalIgnoreCase))
                {
                    string lookupTable = config["lookupTable"]?.ToString()?.ToLower() ?? "";
                    int? idValue = null;

                    // 1. Prefer the id found in formdetails JSON
                    if (formDetailsObj != null)
                    {
                        var foundField = FormJsonHelper.FindFieldRecursively(formDetailsObj, field);
                        if (foundField?["value"] != null
                            && int.TryParse(foundField["value"]!.ToString(), out int formId))
                        {
                            idValue = formId;
                        }
                    }

                    // 2. Fall back to the entity property (with "Id" suffix fallback)
                    if (idValue == null)
                    {
                        var property = entityObject.GetType()
                            .GetProperty(field, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance)
                            ?? entityObject.GetType()
                                .GetProperty(field + "Id", BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance);

                        if (property != null)
                        {
                            var val = property.GetValue(entityObject);
                            if (val != null && int.TryParse(val.ToString(), out int entityId))
                                idValue = entityId;
                        }
                    }

                    if (idValue.HasValue)
                    {
                        int id = idValue.Value;
                        valueToken = lookupTable switch
                        {
                            "district" =>
                                dbContext.District.FirstOrDefault(d => d.Districtid == id)?.Districtname is string dn
                                    ? JToken.FromObject(dn) : null,

                            "districtdivision" =>
                                dbContext.District.FirstOrDefault(d => d.Districtid == id)?.Division is int dv
                                    ? JToken.FromObject(dv) : null,

                            "tehsil" =>
                                dbContext.Tehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname is string tn
                                    ? JToken.FromObject(tn) : null,

                            "tswotehsil" =>
                                dbContext.Tswotehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname is string tsn
                                    ? JToken.FromObject(tsn) : null,

                            "block" =>
                                dbContext.Blocks.FirstOrDefault(b => b.Blockid == id)?.Blockname is string bn
                                    ? JToken.FromObject(bn) : null,

                            "village" =>
                                dbContext.Villages.FirstOrDefault(v => v.Villageid == id)?.Villagename is string vn
                                    ? JToken.FromObject(vn) : null,

                            "halqapanchayat" =>
                                dbContext.Halqapanchayat.FirstOrDefault(h => h.Halqapanchayatid == id)?.Halqapanchayatname is string hn
                                    ? JToken.FromObject(hn) : null,

                            "muncipality" =>
                                dbContext.Muncipalities.FirstOrDefault(m => m.Muncipalityid == id)?.Muncipalityname is string mn
                                    ? JToken.FromObject(mn) : null,

                            "ward" =>
                                dbContext.Wards.FirstOrDefault(w => w.Wardcode == id)?.Wardno is int wn
                                    ? JToken.FromObject(wn) : null,

                            "division" =>
                                id == 1 ? (JToken)"JAMMU"
                              : id == 2 ? (JToken)"KASHMIR"
                              : JToken.FromObject(id),

                            _ => null,
                        };
                    }
                }

                return IsEmptyOrMissing(valueToken) ? null : NormalizeBrackets(valueToken);
            }

            // ── CASE 2: Nested object — recurse, skipping any null children
            if (fieldMapping is JObject nestedObject)
            {
                JObject result = new JObject();
                foreach (var prop in nestedObject.Properties())
                {
                    var child = MapServiceFieldsFromForm(formDetailsObj, prop.Value, workflowJson, entityObject, dbContext);
                    if (child == null) continue;   // field missing/empty → don't include
                    result[prop.Name] = child;
                }

                // ✅ FIXED: Return the JObject directly. Do not wrap it in a JArray.
                return result;
            }

            return null;
        }

        /// <summary>
        /// True when every top-level value looks like a field descriptor
        /// (has both "type" and "field"). Distinguishes a flat Fieldmappings
        /// payload (like webservice id=4) from an event-keyed wrapper.
        /// </summary>
        private static bool LooksLikeFlatFieldMapping(JObject mappings)
        {
            if (mappings == null || mappings.Count == 0) return false;
            foreach (var prop in mappings.Properties())
            {
                if (prop.Value is not JObject obj) return false;
                if (obj["type"] == null || obj["field"] == null) return false;
            }
            return true;
        }

        /// <summary>
        /// Turns the raw Corrigendumfields JSON stored on the corrigendum row into the shape
        /// the external API expects:
        ///   { "FieldName": { "old_value": ..., "new_value": ... }, ... }
        /// Strips "Files", "additional_values", and "supporting_document".
        /// Returns a JObject (nested object), not a string.
        /// </summary>
        /// 
        // Strict date formats recognised in corrigendum values. The output is
        // always normalised to yyyy-MM-dd, regardless of which format matched.
        private static readonly string[] DateValueFormats = new[]
        {
            "yyyy-MM-dd",
            "yyyy/MM/dd",
            "dd/MM/yyyy",
            "d/M/yyyy",
            "dd-MM-yyyy",
            "d-M-yyyy",
            "dd MMM yyyy",
            "d MMM yyyy",
            "dd MMMM yyyy",
            "d MMMM yyyy",
        };

        // If the token is a string that matches one of the strict date formats,
        // rewrite it as yyyy-MM-dd. Non-string tokens, empty strings, and strings
        // that do not match any known date format are returned unchanged, so
        // ordinary text fields, numbers, and IDs are never touched.
        private static JToken? NormalizeDateValue(JToken? token)
        {
            if (token == null || token.Type != JTokenType.String)
                return token;

            var raw = token.ToString();
            if (string.IsNullOrWhiteSpace(raw))
                return token;

            var trimmed = raw.Trim();

            if (DateTime.TryParseExact(
                    trimmed,
                    DateValueFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var parsed))
            {
                return new JValue(
                    parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }

            return token;
        }

        private static JObject? CleanCorrectionFieldsObject(string? corrigendumFieldsJson)
        {
            if (string.IsNullOrWhiteSpace(corrigendumFieldsJson))
                return null;

            try
            {
                var source = JObject.Parse(corrigendumFieldsJson);
                var output = new JObject();

                foreach (var prop in source.Properties())
                {
                    // Drop the global Files block entirely
                    if (string.Equals(prop.Name, "Files", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (prop.Value is not JObject fieldObj)
                        continue;

                    var oldVal = fieldObj["old_value"];
                    var newVal = fieldObj["new_value"];

                    // Nothing to send if neither old nor new value is present
                    if (IsEmptyOrMissing(oldVal) && IsEmptyOrMissing(newVal))
                        continue;

                    var clean = new JObject();

                    if (!IsEmptyOrMissing(oldVal))
                        clean["old_value"] = NormalizeDateValue(oldVal);

                    if (!IsEmptyOrMissing(newVal))
                        clean["new_value"] = NormalizeDateValue(newVal);

                    output[prop.Name] = clean;
                }

                return output;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// True when every top-level value of the object looks like a field descriptor
        /// (i.e., has both "type" and "field" keys). This distinguishes a flat
        /// Fieldmappings payload from an event-keyed wrapper.
        /// </summary>

        public JToken ReorderFormDetails(JToken formDetailsToken, string applicationId, bool isSanctioned)
        {
            if (formDetailsToken is not JObject formDetailsObject)
                return formDetailsToken;

            // Fetch sanctioned corrigendums
            var corrigendums = dbcontext.Corrigendum
                .Where(co => co.Referencenumber == applicationId && co.Status == "Sanctioned")
                .ToList();

            // Ensure Documents section exists
            if (!formDetailsObject.ContainsKey("Documents") || formDetailsObject["Documents"] is not JArray)
            {
                formDetailsObject["Documents"] = new JArray();
            }

            var documentsArray = (JArray)formDetailsObject["Documents"]!;

            // Filter out invalid "Other" documents
            var filteredDocs = new JArray(
                documentsArray.Children<JObject>().Where(doc =>
                {
                    var name = doc["name"]?.ToString();
                    var enclosure = doc["Enclosure"]?.ToString();
                    return !(name == "Other" && (string.IsNullOrEmpty(enclosure) || enclosure == "Please Select"));
                })
            );

            // Add Sanction Letter if sanctioned
            if (isSanctioned)
            {
                filteredDocs.Add(new JObject
        {
            { "label", "Sanction Letter" },
            { "name", "Sanction Letter" },
            { "Enclosure", "Sanction Letter" },
            { "File", applicationId.Replace("/", "_") + "_SanctionLetter.pdf" }
        });
            }

            // Add Corrigendum Sanction Letters
            foreach (var corrigendum in corrigendums)
            {
                filteredDocs.Add(new JObject
        {
            { "label", "Corrigendum Sanction Letter" },
            { "name", "Corrigendum Sanction Letter" },
            { "Enclosure", "Corrigendum Sanction Letter" },
            { "File", corrigendum.Corrigendumid.Replace("/", "_") + "_CorrigendumSanctionLetter.pdf" }
        });
            }

            // Store final Documents array (will be added last)
            var finalDocuments = filteredDocs;

            // Start building the reordered object
            var reordered = new JObject();

            // 1. Location - First
            if (formDetailsObject["Location"] != null)
            {
                reordered["Location"] = formDetailsObject["Location"];
            }

            // 2. Applicant Details - Second
            if (formDetailsObject["Applicant Details"] != null)
            {
                reordered["Applicant Details"] = formDetailsObject["Applicant Details"];
            }

            // 3. All other sections EXCEPT Location, Applicant Details, Bank Details, Documents, Declearation
            foreach (var prop in formDetailsObject.Properties())
            {
                string name = prop.Name;
                if (name != "Location" &&
                    name != "Applicant Details" &&
                    name != "Bank Details" &&
                    name != "Documents" &&
                    name != "Declearation")
                {
                    reordered[name] = prop.Value;
                }
            }

            // 4. Bank Details - Second Last (if exists)
            if (formDetailsObject["Bank Details"] != null)
            {
                reordered["Bank Details"] = formDetailsObject["Bank Details"];
            }

            // 5. Documents - Always Last
            reordered["Documents"] = finalDocuments;

            // "Declearation" remains excluded as per original logic

            return reordered;
        }

        private static string FormatSectionKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return key;

            var result = Regex.Replace(key, "([a-z])([A-Z])", "$1 $2");
            return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(result);
        }

        private static string FormatFieldLabel(string label)
        {
            if (string.IsNullOrEmpty(label)) return label;

            return label.EndsWith(":") ? label : $"{label}:";
        }

        private string ConvertValueForDisplay(string name, string value)
        {
            if (string.IsNullOrEmpty(value)) return value;

            if (name.Contains("District", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int districtId))
            {
                return GetDistrictName(districtId);
            }
            else if (name.Equals("Tehsil", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int tehsilId))
            {
                return dbcontext.Tswotehsil.FirstOrDefault(m => m.Tehsilid == tehsilId)?.Tehsilname ?? "";
            }
            else if (name.EndsWith("Tehsil", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int Tehsilid))
            {
                return GetTehsilName(Tehsilid);
            }
            else if (name.Contains("Muncipality", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int muncipalityId))
            {
                return dbcontext.Muncipalities.FirstOrDefault(m => m.Muncipalityid == muncipalityId)?.Muncipalityname ?? "";
            }
            else if (name.Contains("Block", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int BlockId))
            {
                return dbcontext.Blocks.FirstOrDefault(m => m.Blockid == BlockId)?.Blockname ?? "";
            }
            else if (name.Contains("Ward", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int WardId))
            {
                return dbcontext.Wards.FirstOrDefault(m => m.Wardcode == WardId)?.Wardno.ToString() ?? "";
            }
            else if (name.Contains("Village", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int Villageid))
            {
                return dbcontext.Villages.FirstOrDefault(m => m.Villageid == Villageid)?.Villagename ?? "";
            }

            return value;
        }

        private void UpdateOfficerActionFormLabels(JObject officerClone, dynamic formDetails)
        {
            var officerRoles = dbcontext.Users
                .Where(u => u.Usertype == "Officer" && u.Additionaldetails != null)
                .AsEnumerable()
                .Select(u => JsonConvert.DeserializeObject<Dictionary<string, dynamic>>(u.Additionaldetails!))
                .Where(details => details != null && details.ContainsKey("AccessLevel"))
                .Select(details => details!["AccessLevel"])
                .Distinct()
                .ToList();

            if (officerClone.TryGetValue("actionForm", out var actionFormToken) && actionFormToken is JArray actionFormArray)
            {
                foreach (var field in actionFormArray.Children<JObject>())
                {
                    if (field.TryGetValue("options", out var optionsToken) && optionsToken is JArray optionsArray)
                    {
                        foreach (var option in optionsArray.Children<JObject>())
                        {
                            string? label = option["label"]?.ToString();
                            if (string.IsNullOrWhiteSpace(label)) continue;

                            foreach (var role in officerRoles)
                            {
                                if (label.Contains(role!, StringComparison.OrdinalIgnoreCase))
                                {
                                    string area = GetOfficerArea(role, formDetails);
                                    option["label"] = $"{label} {area}";
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        private void ReplaceCodeFieldsWithNames(JToken formDetails, bool doBankName = true)
        {
            var lookupMap = new Dictionary<string, Func<int, string>>
            {
                { "District", GetDistrictName },
                { "Tehsil", id=>dbcontext.Tswotehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname ?? "" },
                { "PresentTehsil", id => dbcontext.Tehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname ?? "" },
                { "PermanentTehsil", id => dbcontext.Tehsil.FirstOrDefault(t => t.Tehsilid == id)?.Tehsilname ?? "" },
                { "Muncipality", id => dbcontext.Muncipalities.FirstOrDefault(m => m.Muncipalityid == id)?.Muncipalityname ?? "" },
                { "Block", id => dbcontext.Blocks.FirstOrDefault(m => m.Blockid == id)?.Blockname ?? "" },
                { "HalqaPanchayat", id => dbcontext.Halqapanchayat.FirstOrDefault(m => m.Halqapanchayatid == id)?.Halqapanchayatname ?? "" },
                { "Village", id => dbcontext.Villages.FirstOrDefault(m => m.Villageid == id)?.Villagename ?? "" },
                { "WardNo", id => dbcontext.Wards.FirstOrDefault(w => w.Wardcode == id)?.Wardno.ToString() ?? "" },
            };

            if (doBankName)
            {
                lookupMap["BankName"] =
                    id => dbcontext.Bank.FirstOrDefault(b => b.Id == id)?.Bankname ?? "";
            }

            foreach (var section in formDetails.Children<JProperty>())
            {
                foreach (var fieldToken in section.Value.Children<JObject>())
                {
                    ProcessField(fieldToken, lookupMap);

                    if (fieldToken["additionalFields"] is JArray additionalFields)
                    {
                        foreach (var additional in additionalFields.OfType<JObject>())
                            ProcessField(additional, lookupMap);
                    }
                }
            }
        }

        private static void ProcessField(JObject field, Dictionary<string, Func<int, string>> lookupMap)
        {
            var name = field["name"]?.ToString() ?? "";
            var valueStr = field["value"]?.ToString();

            if (!int.TryParse(valueStr, out int code)) return;

            foreach (var key in lookupMap.Keys)
            {
                if (name.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    field["value"] = lookupMap[key](code);
                    return;
                }
            }

            foreach (var key in lookupMap.Keys)
            {
                if (name.EndsWith(key, StringComparison.OrdinalIgnoreCase))
                {
                    field["value"] = lookupMap[key](code);
                    return;
                }
            }
        }

        private static void FormatDateFields(JToken formDetails)
        {
            foreach (var section in formDetails.Children<JProperty>())
            {
                foreach (var field in section.Value.Children<JObject>())
                {
                    TryFormatDate(field);

                    if (field["additionalFields"] is JArray additionalFields)
                    {
                        foreach (var additional in additionalFields.OfType<JObject>())
                            TryFormatDate(additional);
                    }
                }
            }
        }

        private static void TryFormatDate(JObject field)
        {
            if (DateTime.TryParse(field["value"]?.ToString(), out DateTime dt))
            {
                field["value"] = dt.ToString("dd MMM yyyy");
            }
        }

        // Revokes pull-back rights of the neighbouring officers once the CURRENT officer
        // opens the application. openerRole is the designation of whoever is opening it:
        // if it is not the current officer (e.g. the sender just viewing what they forwarded),
        // nothing is revoked, so the sender keeps the ability to pull it back.
        private static void UpdateWorkflowFlags(JArray officerArray, int currentPlayerId, string? openerRole = null)
        {
            if (openerRole != null)
            {
                var current = officerArray.FirstOrDefault(o => (int)o["playerId"]! == currentPlayerId);
                if (current == null ||
                    !string.Equals(current["designation"]?.ToString()?.Trim(), openerRole.Trim(), StringComparison.OrdinalIgnoreCase))
                    return;
            }

            var previousOfficer = officerArray.FirstOrDefault(o => (int)o["playerId"]! == (currentPlayerId - 1));
            var nextOfficer = officerArray.FirstOrDefault(o => (int)o["playerId"]! == (currentPlayerId + 1));

            if (previousOfficer != null)
                previousOfficer["canPull"] = false;

            if (nextOfficer != null)
                nextOfficer["canPull"] = false;
        }

        private void InjectEditableActionForm(JObject currentOfficerClone, ServicesEntity? serviceDetails, int currentPlayer)
        {
            if (string.IsNullOrWhiteSpace(serviceDetails?.Officereditablefield))
                return;

            var editableFields = JsonConvert.DeserializeObject<List<JObject>>(serviceDetails.Officereditablefield);
            int playerId = (int)currentOfficerClone["playerId"]!;

            var match = editableFields?.FirstOrDefault(f => (int)f["playerId"]! == playerId);
            if (match != null && match["actionForm"] != null)
            {
                currentOfficerClone["actionForm"] = match["actionForm"];
            }
        }

        // Returns true when a field name looks like a date. Matches the substring
        // "date" or "dob" (case-insensitive), or an exact match against the
        // AdditionalDateFieldNames set.
        private static bool IsDateFieldName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;

            if (AdditionalDateFieldNames.Contains(name)) return true;

            var lower = name.ToLowerInvariant();
            return lower.Contains("date") || lower.Contains("dob");
        }

        // Try to parse using the strict format list, then fall back to the general
        // parser as a last resort. The fallback is intentional: some rows may carry
        // a value with an unusual separator that the strict list missed, and
        // dropping the reformat is better than passing an ugly string to the PDF.
        private static bool TryParseAnyFormat(string raw, out DateTime parsed)
        {
            if (DateTime.TryParseExact(
                    raw,
                    IncomingDateFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out parsed))
            {
                return true;
            }

            return DateTime.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out parsed);
        }

        private static void RemoveFieldValueRecursively(JToken token, string fieldName)
        {
            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties().ToList())
                {
                    if (prop.Value is JArray arr)
                    {
                        for (int i = arr.Count - 1; i >= 0; i--)
                        {
                            if (arr[i] is JObject item && item["name"]?.ToString() == fieldName)
                            {
                                arr.RemoveAt(i);
                                continue;
                            }
                            RemoveFieldValueRecursively(arr[i], fieldName);
                        }
                    }
                    else
                    {
                        RemoveFieldValueRecursively(prop.Value, fieldName);
                    }
                }
            }
            else if (token is JArray topArr)
            {
                foreach (var item in topArr)
                    RemoveFieldValueRecursively(item, fieldName);
            }
        }

        // === Workflow, sanction and notification helpers ===========================
        public static dynamic GetWorkFlowSanctionDetails(JArray workflow)
        {
            if (workflow == null || !workflow.Any())
                return null!;

            foreach (var item in workflow)
            {
                if (item["status"] != null)
                {
                    var statusValue = item["status"]?.ToString();

                    if (string.Equals(statusValue, "sanctioned", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(statusValue, "approved", StringComparison.OrdinalIgnoreCase))
                    {
                        return new
                        {
                            completedAt = item["completedAt"]?.ToString(),
                            designation = item["designation"]?.ToString(),
                            remarks = item["remarks"]?.ToString()
                        };
                    }
                }
            }

            return null!;
        }

        public string? GetSanctionedCorrigendum(dynamic WorkFlow, string id)
        {
            foreach (var item in WorkFlow)
            {
                if ((string)item.status == "sanctioned")
                {
                    return id;
                }
            }

            return null;
        }

        public async Task NotifyExpiringEligibilities(string? Serviceid, int pageIndex = 0, int pageSize = 10)
        {
            if (!int.TryParse(Serviceid, out int serviceId))
            {
                _logger.LogWarning("Invalid Serviceid provided");
                return;
            }

            string accessLevel = "State";
            int? accessCode = 0;
            string takenBy = "";
            int? divisionCode = null;
            string resultType = "expiringeligibility";

            if (pageIndex < 0) pageIndex = 0;
            if (pageSize < 1) pageSize = 10;

            var applications = await dbcontext.CitizenApplications
                .FromSqlRaw("SELECT * FROM get_disability_applications(@p_access_level, @p_access_code, @p_service_id, @p_taken_by, @p_division_code, @p_result_type, @p_page_number, @p_page_size)",
                    new NpgsqlParameter("@p_access_level", accessLevel),
                    new NpgsqlParameter("@p_access_code", accessCode ?? (object)DBNull.Value),
                    new NpgsqlParameter("@p_service_id", serviceId),
                    new NpgsqlParameter("@p_taken_by", takenBy),
                    new NpgsqlParameter("@p_division_code", divisionCode ?? (object)DBNull.Value),
                    new NpgsqlParameter("@p_result_type", resultType),
                    new NpgsqlParameter("@p_page_number", pageIndex + 1),
                    new NpgsqlParameter("@p_page_size", pageSize))
                .ToListAsync();

            int mailSentCount = 0;

            foreach (var application in applications)
            {
                var formDetailsObj = JToken.Parse(application.Formdetails ?? "{}");
                string applicantName = GetFieldValue("ApplicantName", formDetailsObj);
                string email = GetFieldValue("Email", formDetailsObj);

                var expiringApplication = dbcontext.ApplicationExpirations
                    .FirstOrDefault(ae => ae.Referencenumber == application.Referencenumber);

                if (expiringApplication != null && !string.IsNullOrEmpty(email))
                {
                    DateTime expirationDate = DateTime.Parse(expiringApplication.ExpirationDate.ToString());

                    string htmlMessage = $@"
                    <div style='font-family: Arial, sans-serif;'>
                        <h2 style='color: #2e6c80;'>UDID Card Validity Expiring</h2>
                        <p><strong>{applicantName}</strong>,</p>
                        <p>
                            This is a reminder that your UDID Card linked to application reference number 
                            <strong>{application.Referencenumber}</strong> is expiring on <strong>{expirationDate:dd MMM yyyy}</strong>.
                        </p>
                        <p>
                            Please renew your UDID card and update your application if a new one has been issued.
                            This is necessary to continue receiving financial assistance without interruption.
                        </p>
                        <p>
                            You can log into the citizen portal and update your UDID card details at your earliest convenience.
                        </p>
                        <p>
                            If you've already renewed your UDID card, kindly ignore this message.
                        </p>
                        <br />
                        <p style='font-size: 12px; color: #888;'>Thank you,<br />Your Application Team</p>
                    </div>";

                    expiringApplication.MailSentCount++;
                    await dbcontext.SaveChangesAsync();

                    await emailSender.SendEmail(email, "Important: UDID Card Validity Expiring", htmlMessage);
                    mailSentCount++;
                }
            }

            _logger.LogInformation("Processed {Count} applications, sent {Mails} mails", applications.Count, mailSentCount);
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

        // === Dashboard, report and validation queries ==============================
        private async Task<object> ExecuteGetDashboardCounts(OfficerDetailsModal officer, int Serviceid, dynamic officerAuthorities)
        {
            // ✅ Use NpgsqlCommand directly — bypass EF Core SqlQueryRaw mapping issues
            var connection = dbcontext.Database.GetDbConnection();
            await connection.OpenAsync();

            // Counter designations are stored in different casings per source:
            // application counters use the role as-is ("District Social Welfare Officer"),
            // while corrigendum/correction/withheld counters are lower-cased.
            // So query once with the role as-is and once lower-cased, and take
            // the corrigendum/correction/withheld columns (9..34) from the lower-cased row.
            async Task<object[]?> ReadDashboardRow(string? role)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT * FROM get_dashboard_counts(@accesslevel, @accesscode, @serviceid, @takenby, @divisioncode, @datatype)";
                command.Parameters.Add(new NpgsqlParameter("@accesslevel", officer.AccessLevel));
                command.Parameters.Add(new NpgsqlParameter("@accesscode", officer.AccessCode ?? (object)DBNull.Value));
                command.Parameters.Add(new NpgsqlParameter("@serviceid", Serviceid));
                command.Parameters.Add(new NpgsqlParameter("@takenby", (object?)role ?? DBNull.Value));
                command.Parameters.Add(new NpgsqlParameter("@divisioncode", officer.AccessLevel == "Division" ? officer.AccessCode : DBNull.Value));
                command.Parameters.Add(new NpgsqlParameter("@datatype", DBNull.Value));

                await using var rd = await command.ExecuteReaderAsync();
                if (!await rd.ReadAsync()) return null;
                var vals = new object[rd.FieldCount];
                rd.GetValues(vals);
                return vals;
            }

            var mainRow = await ReadDashboardRow(officer.Role);
            var lowerRow = await ReadDashboardRow(officer.Role?.Trim().ToLowerInvariant());
            int I(int idx) => Convert.ToInt32(((idx >= 9 && idx <= 34 ? lowerRow : mainRow) ?? mainRow)![idx]);

            var counts = new DashboardCounts();
            var serviceCountsJson = "[]";

            if (mainRow != null)
            {
                counts.PendingCount = I(0);
                counts.ForwardedCount = I(1);
                counts.ReturnedCount = I(2);
                counts.ReturnToEditCount = I(3);
                counts.SanctionedCount = I(4);
                counts.RejectCount = I(5);
                counts.DisbursedCount = I(6);
                counts.TotalApplications = I(7);
                counts.ForwardedSanctionedCount = I(8);
                counts.ForwardedSanctionedCorrigendumCount = I(9);
                counts.ForwardedVerifiedCorrectionCount = I(10);
                counts.CorrigendumPendingCount = I(11);
                counts.CorrigendumForwardedCount = I(12);
                counts.CorrigendumReturnedCount = I(13);
                counts.CorrigendumSanctionedCount = I(14);
                counts.CorrigendumRejectedCount = I(15);
                counts.CorrigendumCount = I(16);
                counts.CorrectionPendingCount = I(17);
                counts.CorrectionForwardedCount = I(18);
                counts.CorrectionReturnedCount = I(19);
                counts.CorrectionSanctionedCount = I(20);
                counts.CorrectionRejectedCount = I(21);
                counts.CorrectionCount = I(22);
                counts.AmendmentPendingCount = I(23);
                counts.AmendmentForwardedCount = I(24);
                counts.AmendmentReturnedCount = I(25);
                counts.AmendmentSanctionedCount = I(26);
                counts.AmendmentRejectedCount = I(27);
                counts.AmendmentCount = I(28);
                counts.TotalWithheldCount = I(29);
                counts.TemporaryWithheldCount = I(30);
                counts.PermanentWithheldCount = I(31);
                counts.WithheldPendingCount = I(32);
                counts.WithheldForwardedCount = I(33);
                counts.WithheldApprovedCount = I(34);
                counts.ShiftedCount = Convert.ToInt64(mainRow[35]);
                counts.LegacyTotal = I(36);
                counts.LegacyPending = I(37);
                counts.LegacyForwarded = I(38);
                counts.LegacySanctioned = I(39);
                counts.LegacyRejected = I(40);
                serviceCountsJson = mainRow[41] is string js ? js : "[]";
            }


            var countList = new List<object>
            {
                new { label = "Total Applications", count = counts.TotalApplications, bgColor = "#6A1B9A", textColor = "#FFFFFF", tableTitle = "Total Applications", forwardedSanctionedCount = counts.ForwardedSanctionedCount },
                new { label = "Pending",            count = counts.PendingCount,      bgColor = "#FF9800", textColor = "#FFFFFF", tableTitle = "Pending Applications" }
            };

            if (officerAuthorities.CanForwardToPlayer)
            {
                countList.Add(new { label = "Forwarded", count = counts.ForwardedCount, bgColor = "#2196F3", textColor = "#FFFFFF", tableTitle = "Forwarded Applications" });
            }

            if (officerAuthorities.CanReturnToPlayer)
            {
                countList.Add(new { label = "Returned", count = counts.ReturnedCount, bgColor = "#f97316", textColor = "#FFFFFF", tableTitle = "Returned Applications" });
            }

            if (officerAuthorities.CanReturnToCitizen)
            {
                countList.Add(new
                {
                    label = "Pending With Citizen",
                    count = counts.ReturnToEditCount,
                    bgColor = "#CE93D8",
                    textColor = "#4A148C",
                    tooltipText = "Application is pending at Citizen level for correction.",
                    tableTitle = "Pending With Citizen Applications"
                });
            }

            if (officerAuthorities.CanSanction)
            {
                countList.Add(new { label = "Sanctioned", count = counts.SanctionedCount, bgColor = "#4CAF50", textColor = "#FFFFFF", tableTitle = "Sanctioned Applications" });
            }

            countList.Add(new { label = "Rejected", count = counts.RejectCount, bgColor = "#F44336", textColor = "#FFFFFF", tableTitle = "Rejected Applications" });

            // Citizen pending (unchanged) — for officers who can't return to citizen
            var citizenPendingList = new List<object>();
            if (!officerAuthorities.CanReturnToCitizen)
            {
                citizenPendingList.Add(new
                {
                    label = "Pending With Citizen",
                    count = counts.ReturnToEditCount,
                    bgColor = "#CE93D8",
                    textColor = "#4A148C",
                    tooltipText = "Applications returned to citizens, awaiting resubmission.",
                    tableTitle = "Pending With Citizen Applications"
                });
            }


            // Build corrigendum list
            var corrigendumList = new List<object>();
            if (counts.CorrigendumCount > 0 || officerAuthorities.CanCorrigendum)
            {
                corrigendumList.Add(new { label = "Total Corrigendum", count = counts.CorrigendumCount, bgColor = "#5B21B6", textColor = "#FFFFFF", tableTitle = "Total Corrigendum Applications", forwardedSanctionedCount = counts.ForwardedSanctionedCorrigendumCount });
                corrigendumList.Add(new { label = "Pending", count = counts.CorrigendumPendingCount, bgColor = "#F76F15", textColor = "#FFFFFF", tableTitle = "Pending Corrigendum" });
                corrigendumList.Add(new { label = "Forwarded", count = counts.CorrigendumForwardedCount, bgColor = "#0ea5e9", textColor = "#FFFFFF", tableTitle = "Forwarded Corrigendum" });
                corrigendumList.Add(new { label = "Returned", count = counts.CorrigendumReturnedCount, bgColor = "#f97316", textColor = "#FFFFFF", tableTitle = "Returned Corrigendum" });
                corrigendumList.Add(new { label = "Sanctioned", count = counts.CorrigendumSanctionedCount, bgColor = "#10b981", textColor = "#FFFFFF", tableTitle = "Sanctioned Corrigendum" });
                corrigendumList.Add(new { label = "Rejected", count = counts.CorrigendumRejectedCount, bgColor = "#ef4444", textColor = "#FFFFFF", tableTitle = "Rejected Corrigendum" });
            }

            // Build correction list
            var correctionList = new List<object>();
            if (counts.CorrectionCount > 0)
            {
                correctionList.Add(new { label = "Total Correction", count = counts.CorrectionCount, bgColor = "#0D9488", textColor = "#FFFFFF", tableTitle = "Total Correction Applications", forwardedSanctionedCount = counts.ForwardedVerifiedCorrectionCount });
                correctionList.Add(new { label = "Pending", count = counts.CorrectionPendingCount, bgColor = "#F76F15", textColor = "#FFFFFF", tableTitle = "Pending Correction" });
                correctionList.Add(new { label = "Forwarded", count = counts.CorrectionForwardedCount, bgColor = "#0ea5e9", textColor = "#FFFFFF", tableTitle = "Forwarded Correction" });
                correctionList.Add(new { label = "Returned", count = counts.CorrectionReturnedCount, bgColor = "#f97316", textColor = "#FFFFFF", tableTitle = "Returned Correction" });
                correctionList.Add(new { label = "Verified", count = counts.CorrectionSanctionedCount, bgColor = "#10b981", textColor = "#FFFFFF", tableTitle = "Verified Correction" });
                correctionList.Add(new { label = "Rejected", count = counts.CorrectionRejectedCount, bgColor = "#ef4444", textColor = "#FFFFFF", tableTitle = "Rejected Correction" });
            }

            // Build amendment list
            var amendmentList = new List<object>();
            if (counts.AmendmentCount > 0)
            {
                amendmentList.Add(new { label = "Total Amendment", count = counts.AmendmentCount, bgColor = "#15803D", textColor = "#FFFFFF", tableTitle = "Total Amendment Applications" });
                amendmentList.Add(new { label = "Pending", count = counts.AmendmentPendingCount, bgColor = "#F76F15", textColor = "#FFFFFF", tableTitle = "Pending Amendment" });
                amendmentList.Add(new { label = "Forwarded", count = counts.AmendmentForwardedCount, bgColor = "#0ea5e9", textColor = "#FFFFFF", tableTitle = "Forwarded Amendment" });
                amendmentList.Add(new { label = "Returned", count = counts.AmendmentReturnedCount, bgColor = "#f97316", textColor = "#FFFFFF", tableTitle = "Returned Amendment" });
                amendmentList.Add(new { label = "Sanctioned", count = counts.AmendmentSanctionedCount, bgColor = "#10b981", textColor = "#FFFFFF", tableTitle = "Sanctioned Amendment" });
                amendmentList.Add(new { label = "Rejected", count = counts.AmendmentRejectedCount, bgColor = "#ef4444", textColor = "#FFFFFF", tableTitle = "Rejected Amendment" });
            }



            // Shifted
            if (counts.ShiftedCount > 0)
            {
                countList.Add(new { label = "Shifted To Another Location", count = counts.ShiftedCount, tableTitle = "Shifted Applications", bgColor = "#ec4899", textColor = "#FFFFFF" });
            }

            // Withheld
            var withheldCountList = new List<object>
        {
            new { label = "Total Withheld Applications", count = counts.TotalWithheldCount, tooltipText = "Total Withheld Applications", tableTitle = "Total Withheld Applications", bgColor = "#FFCC00", textColor = "#000000" },
            // new { label = "Temporary Withheld", count = counts.TemporaryWithheldCount, tooltipText = "Temporary Withheld Applications", tableTitle = "Temporary Withheld Applications", bgColor = "#F76F15", textColor = "#FFFFFF" },
            // new { label = "Permanent Withheld", count = counts.PermanentWithheldCount, tooltipText = "Permanent Withheld Applications", tableTitle = "Permanent Withheld Applications", bgColor = "#b91c1c", textColor = "#FFFFFF" },
            new { label = "Withheld Pending", count = counts.WithheldPendingCount, tooltipText = "Withheld Applications with Pending Status", tableTitle = "Withheld Pending Applications", bgColor = "#FFCC00", textColor = "#000000" },
            new { label = "Withheld Forwarded", count = counts.WithheldForwardedCount, tooltipText = "Withheld Applications with Forwarded Status", tableTitle = "Withheld Forwarded Applications", bgColor = "#FFCC00", textColor = "#000000" },
            new { label = "Withheld Approved", count = counts.WithheldApprovedCount, tooltipText = "Withheld Applications with Approved Status", tableTitle = "Withheld Approved Applications", bgColor = "#FFCC00", textColor = "#000000" }
        };

            // Service-specific cards: defined per service in dashboard_metric_definitions
            // and counted by dashboard_counters (no per-service code here).
            var temporaryCountList = JArray.Parse(serviceCountsJson)
                .Select(m => (object)new
                {
                    label = (string?)m["label"],
                    count = (long?)m["count"] ?? 0L,
                    tooltipText = (string?)m["tooltipText"],
                    tableTitle = (string?)m["tableTitle"],
                    bgColor = (string?)m["bgColor"],
                    textColor = (string?)m["textColor"]
                })
                .ToList();

            // Legacy counts
            var legacyCountList = new List<object>
        {
            new { label = "Total Applications", count = counts.LegacyTotal, bgColor = "#6A1B9A", textColor = "#FFFFFF", tableTitle = "Total Legacy Applications" },
            new { label = "Pending", count = counts.LegacyPending, bgColor = "#FF9800", textColor = "#FFFFFF", tableTitle = "Pending Legacy Applications" },
            new { label = "Forwarded", count = counts.LegacyForwarded, bgColor = "#2196F3", textColor = "#FFFFFF", tableTitle = "Forwarded Legacy Applications" },
            new { label = "Sanctioned", count = counts.LegacySanctioned, bgColor = "#4CAF50", textColor = "#FFFFFF", tableTitle = "Sanctioned Legacy Applications" },
            new { label = "Rejected", count = counts.LegacyRejected, bgColor = "#F44336", textColor = "#FFFFFF", tableTitle = "Rejected Legacy Applications" }
        };

            // Build result
            var result = new ExpandoObject();
            var dict = (IDictionary<string, object>)result!;

            dict["countList"] = countList;
            dict["corrigendumList"] = corrigendumList;
            dict["correctionList"] = correctionList;
            dict["amendmentList"] = amendmentList;
            dict["withheldCountList"] = withheldCountList;
            dict["citizenPendingList"] = citizenPendingList;
            dict["legacyCountList"] = legacyCountList;
            dict["canSanction"] = officerAuthorities.CanSanction;
            dict["canHavePool"] = officerAuthorities.CanHavePool;
            dict["canCorrigendum"] = officerAuthorities.CanCorrigendum;
            dict["officerAuthorities"] = officerAuthorities;

            if (Serviceid == 1)
                dict["temporaryCountList"] = temporaryCountList;

            return result;
        }

        private async Task<string> GetAgeRangesFromBody()
        {
            try
            {
                // Enable rewinding the request body
                Request.EnableBuffering();

                using (var reader = new StreamReader(Request.Body, leaveOpen: true))
                {
                    var body = await reader.ReadToEndAsync();
                    Request.Body.Position = 0; // Reset the stream position

                    if (!string.IsNullOrEmpty(body))
                    {
                        var json = Newtonsoft.Json.Linq.JObject.Parse(body);
                        if (json["ageRanges"] != null)
                        {
                            return json["ageRanges"]!.ToString();
                        }
                    }
                }
                return null!;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading age ranges from request body");
                return null!;
            }
        }

        public IActionResult GetApplicationsForAadhaarValidation(int pageIndex = 0, int pageSize = 10, int serviceId = 1)
        {
            var officerDetails = GetOfficerDetails();

            var parameters = new[]
            {
                new NpgsqlParameter("@role", officerDetails.Role),
                new NpgsqlParameter("@accesslevel", officerDetails.AccessLevel),
                new NpgsqlParameter("@accesscode", officerDetails.AccessCode),
                new NpgsqlParameter("@applicationstatus", "sanctioned"),
                new NpgsqlParameter("@serviceid", serviceId),
                new NpgsqlParameter("@pageindex", pageIndex),
                new NpgsqlParameter("@pagesize", pageSize),
                new NpgsqlParameter("@ispaginated", 1),
                new NpgsqlParameter("@datatype", "legacy"),
                new NpgsqlParameter("@aadhaarfilter", "empty")
            };

            var response = dbcontext.Database
                .SqlQueryRaw<AadhaarValidationApplicationDto>(
                    "SELECT * FROM get_applications_for_aadhaar_validation(@role, @accesslevel, @accesscode, @applicationstatus, @serviceid, @pageindex, @pagesize, @ispaginated, @datatype, @aadhaarfilter)",
                    parameters
                )
                .ToList();

            int totalRecords = response.Count > 0 ? (int)response[0].TotalRecords : 0;

            // Rest of your code remains the same...
            List<dynamic> columns =
            [
                new { accessorKey = "sno", header = "S.No" },
                new { accessorKey = "referenceNumber", header = "Reference Number" },
                new { accessorKey = "applicantName", header = "Applicant Name" },
                new { accessorKey = "parentage", header = "Parentage" },
                new { accessorKey = "dob", header = "Date Of Birth" },
            ];
            List<dynamic> data = [];

            foreach (var app in response)
            {
                var customActions = new List<dynamic>();
                customActions.Add(new
                {
                    type = "ValidateAadhaar",
                    tooltip = "Validate",
                    color = "#10B981",
                    actionFunction = "handleValidateAadhaar"
                });
                var formDetails = JObject.Parse(app.FormDetails!);
                _logger.LogInformation($"---------- Form Details: {formDetails} ---------------");

                var dob = GetFieldValue("DateOfBirth", formDetails);
                if (DateTime.TryParse(dob, out DateTime dobDate))
                {
                    dob = dobDate.ToString("dd MMM yyyy");
                }
                data.Add(new
                {
                    sno = data.Count + 1 + (pageIndex * pageSize),
                    referenceNumber = app.ReferenceNumber,
                    applicantName = GetFieldValue("ApplicantName", formDetails) ?? "N/A",
                    parentage = GetFieldValue("Parentage", formDetails) ?? "N/A",
                    dob = dob ?? "N/A",
                    input = true,
                    customActions,
                });
            }

            return Json(new
            {
                data,
                columns,
                totalRecords
            });
        }

        // === Corrigendum helpers ===================================================
        private List<dynamic> BuildCorrigendumActions(JArray workflow, int currentPlayerIndex,
             string corrigendumType, JToken formDetails)
        {
            var actions = new List<dynamic> { new { label = "Reject", value = "reject" } };

            if (currentPlayerIndex > 0)
            {
                var prevOfficer = workflow[currentPlayerIndex - 1];
                string prevOfficerDesignation = (string)prevOfficer["designation"]!;
                string prevOfficerAccessLevel = (string)prevOfficer["accessLevel"]!;
                string officerArea = GetOfficerArea(prevOfficerAccessLevel, formDetails);
                actions.Add(new { label = $"Return to {prevOfficerDesignation} {officerArea}", value = "return" });

                // For Correction type, add Verify action
                if (corrigendumType == "Correction")
                {
                    actions.Add(new { label = $"Verify", value = "verified" });
                }
            }

            // Check if current officer is sanction officer
            var sanctionOfficer = workflow.FirstOrDefault(o => o["status"]?.ToString() == "sanctioned");
            var currentCorrigendumOfficer = workflow[currentPlayerIndex]; // Renamed

            if (sanctionOfficer != null && sanctionOfficer["designation"]?.ToString() == currentCorrigendumOfficer["designation"]?.ToString())
            {
                actions.Add(new { label = $"Issue {corrigendumType}", value = "sanction" });
            }
            else if (workflow.Count > currentPlayerIndex + 1)
            {
                var nextOfficer = workflow[currentPlayerIndex + 1];
                string nextOfficerDesignation = (string)nextOfficer["designation"]!;
                string nextOfficerAccessLevel = (string)nextOfficer["accessLevel"]!;
                string officerArea = GetOfficerArea(nextOfficerAccessLevel, formDetails);
                actions.Add(new { label = $"Forward to {nextOfficerDesignation} {officerArea}", value = "forward" });
            }

            return actions;
        }

        /// <summary>
        /// Walks every field in the corrigendum object and, for any field that is
        /// a date (either by name — contains "date" / "dob" — or by inclusion in
        /// <see cref="AdditionalDateFieldNames"/>), rewrites old_value / new_value
        /// to the dd/MM/yyyy format the sanction letter expects.
        /// Non-date fields (account numbers, names, IDs) are never touched because
        /// they do not match any format in <see cref="IncomingDateFormats"/>.
        /// </summary>
        private static void NormalizeCorrigendumDateValues(JObject corrigendumFields)
        {
            if (corrigendumFields == null) return;

            foreach (var prop in corrigendumFields.Properties().ToList())
            {
                var fieldName = prop.Name;

                // Skip the Files block
                if (string.Equals(fieldName, "Files", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Only transform fields that look like dates
                if (!IsDateFieldName(fieldName))
                    continue;

                // Each field is expected to be an object with old_value / new_value
                if (prop.Value is not JObject fieldObj)
                    continue;

                foreach (var key in new[] { "old_value", "new_value" })
                {
                    var token = fieldObj[key];
                    if (token == null || token.Type != JTokenType.String)
                        continue;

                    var raw = token.ToString();
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;

                    if (TryParseAnyFormat(raw.Trim(), out var parsed))
                    {
                        fieldObj[key] = parsed.ToString(
                            "dd/MM/yyyy", CultureInfo.InvariantCulture);
                    }
                    // else: leave value untouched — best-effort normalisation
                }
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
                            // Expiry-style fields (e.g. UDID "valid upto") are legitimately in the
                            // future, so they may run up to 50 years ahead. Every other date must
                            // still not be later than the current year.
                            bool isExpiryField =
                                prop.Name.Contains("ValidUpto", StringComparison.OrdinalIgnoreCase) ||
                                prop.Name.Contains("Expiry", StringComparison.OrdinalIgnoreCase) ||
                                prop.Name.Contains("Expire", StringComparison.OrdinalIgnoreCase);
                            int maxYear = isExpiryField ? DateTime.Now.Year + 50 : DateTime.Now.Year;

                            if (parsedDate.Year < 1900 || parsedDate.Year > maxYear)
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

        // === Withheld application helpers ==========================================
        // A withheld record is "active" (still editable / in-flight) until it reaches
        // a terminal status. Approved/completed records are treated as immutable
        // history, so any further action spins up a new record instead.
        private static bool IsWithheldRecordActive(WithheldApplications wa)
        {
            if (wa == null) return false;
            var s = (wa.LatestWfStatus ?? wa.Status ?? "").Trim().ToLower();
            return s != "approved" && s != "sanctioned" && s != "legacy data";
        }

        public IActionResult GetWithheldApplication(string referenceNumber, string serviceId)
        {
            if (string.IsNullOrEmpty(referenceNumber) || string.IsNullOrEmpty(serviceId))
            {
                return Json(new { status = false, response = "Reference number and service ID are required." });
            }

            if (!int.TryParse(serviceId, out int parsedServiceId))
            {
                return Json(new { status = false, response = "Invalid service ID format." });
            }

            var officer = GetOfficerDetails();
            if (officer == null)
            {
                return Json(new { status = false, response = "Unauthorized: Officer details not found." });
            }

            // 1. Load ALL withheld records for this application (ordered oldest → newest)
            var allWithheldRecords = dbcontext.WithheldApplications
                .Where(wa => wa.Referencenumber == referenceNumber && wa.Serviceid == parsedServiceId)
                .OrderBy(wa => wa.WithheldId)
                .ToList();

            var withheldApplication = allWithheldRecords.FirstOrDefault(IsWithheldRecordActive);
            var lastWithheldRecord = allWithheldRecords.LastOrDefault();
            var displayRecord = withheldApplication ?? lastWithheldRecord;

            // ★ NEW: Compute the locked-release flag early so it can gate the Reject option.
            // This is the case where the record is actively withheld AND approved — the only
            // legal action is to release it. Reject is NOT offered in that state.
            bool isCurrentlyWithheldAndApproved =
                displayRecord != null
                && displayRecord.Iswithheld == true
                && string.Equals(displayRecord.Status, "approved", StringComparison.OrdinalIgnoreCase);

            // ★ REVOKE PULL PERMISSION: When the current officer opens the withheld application,
            // revoke the previous officer's ability to pull it back.
            if (withheldApplication != null && !string.IsNullOrEmpty(withheldApplication.Workflow))
            {
                try
                {
                    var withheldWfArray = JArray.Parse(withheldApplication.Workflow);
                    UpdateWorkflowFlags(withheldWfArray, withheldApplication.Currentplayer ?? 0, officer.Role);
                    withheldApplication.Workflow = JsonConvert.SerializeObject(withheldWfArray);

                    // EF Core is tracking withheldApplication, so SaveChanges will persist the updated JSON
                    dbcontext.SaveChanges();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to update withheld workflow flags for {Ref}", referenceNumber);
                }
            }

            bool hasAnyRecord = allWithheldRecords.Count > 0;
            bool hasActiveRecord = withheldApplication != null;
            bool isNewRecordMode = hasAnyRecord && !hasActiveRecord;

            var citizenApplication = dbcontext.CitizenApplications
                .FirstOrDefault(ca => ca.Referencenumber == referenceNumber && ca.Serviceid == parsedServiceId);

            var service = dbcontext.Services.FirstOrDefault(s => s.Serviceid == parsedServiceId);
            List<dynamic> workflow;

            try
            {
                workflow = JsonConvert.DeserializeObject<List<dynamic>>(service!.Officereditablefield!) ?? new List<dynamic>();
            }
            catch (JsonException ex)
            {
                return StatusCode(500, $"Error parsing workflow: {ex.Message}");
            }

            if (workflow.Count == 0)
                return Json(new { status = false, response = "No workflow defined for this service." });

            dynamic currentOfficer = workflow.FirstOrDefault(p => p.designation == officer.Role)!;
            if (currentOfficer == null)
                return Json(new { status = false, response = "Officer not part of the workflow." });

            int currentPlayerId = (int)currentOfficer.playerId;
            bool isLastPlayer = currentPlayerId == workflow.Count - 1;
            bool canWithhold = (bool?)currentOfficer.canWithhold ?? false;
            bool canDirectWithheld = (bool?)currentOfficer.canDirectWithheld ?? false;

            // Determine if current officer is the one who sanctioned
            bool isSanctioningOfficer = false;
            if (citizenApplication != null && !string.IsNullOrEmpty(citizenApplication.Workflow))
            {
                try
                {
                    var citizenWorkflowHistory = JsonConvert.DeserializeObject<List<dynamic>>(citizenApplication.Workflow);
                    var sanctionEntry = citizenWorkflowHistory?
                        .LastOrDefault(h => h.status?.ToString()?.Equals("sanctioned", StringComparison.OrdinalIgnoreCase) == true);

                    if (sanctionEntry != null)
                    {
                        var sanctionPlayerId = sanctionEntry.playerId != null ? (int)sanctionEntry.playerId : -1;
                        var sanctionDesignation = sanctionEntry.designation?.ToString() ?? "";
                        var sanctionOfficerName = sanctionEntry.officer?.ToString() ?? "";

                        if (sanctionPlayerId == currentPlayerId ||
                            sanctionDesignation.Equals(officer.Role, StringComparison.OrdinalIgnoreCase) ||
                            sanctionOfficerName.Equals(officer.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            isSanctioningOfficer = true;
                        }
                    }
                }
                catch (JsonException ex)
                {
                    _logger.LogError($"Error parsing CitizenApplications.Workflow: {ex.Message}");
                }
            }

            if (withheldApplication == null)
            {
                if (citizenApplication == null)
                    return Json(new { status = false, response = "Application not found." });

                if (citizenApplication.Status != "Sanctioned")
                    return Json(new { status = false, response = "Application is not sanctioned and cannot be withheld." });
            }

            // 2. Permission flags on the ACTIVE record
            bool canRemoveFromWithheld = false;
            bool isWithholdingOfficer = false;
            bool isFirstOfficer = false;

            if (withheldApplication != null)
            {
                var historyList = JsonConvert.DeserializeObject<List<dynamic>>(withheldApplication.History ?? "[]");

                // The creator is whoever authored the FIRST history entry — regardless of
                // whether that entry is "forwarded", "withheld", "approved", or "returned".
                var firstHistoryEntry = historyList?.FirstOrDefault();
                isFirstOfficer = firstHistoryEntry != null &&
                    firstHistoryEntry!.ContainsKey("playerId") &&
                    (int)firstHistoryEntry!.playerId == currentPlayerId;

                var withheldEntry = historyList?.LastOrDefault(h => h.status == "withheld" || h.status == "approved");
                if (withheldEntry != null && withheldEntry!.ContainsKey("playerId"))
                {
                    int withheldPlayerId = (int)withheldEntry!.playerId;
                    isWithholdingOfficer = currentPlayerId == withheldPlayerId;
                    canRemoveFromWithheld = currentPlayerId >= withheldPlayerId;
                }
            }

            bool hasPendingReleaseRequest = false;
            string pendingReleaseFromPlayer = "";

            if (withheldApplication != null)
            {
                var historyList = JsonConvert.DeserializeObject<List<dynamic>>(withheldApplication.History ?? "[]");
                var pendingRequest = historyList?.LastOrDefault(h =>
                    h.status == "forwarded" &&
                    (h.remarks?.ToString()?.Contains("release", StringComparison.OrdinalIgnoreCase) == true ||
                     h.remarks?.ToString()?.Contains("remove", StringComparison.OrdinalIgnoreCase) == true));

                if (pendingRequest != null)
                {
                    hasPendingReleaseRequest = true;
                    pendingReleaseFromPlayer = pendingRequest.officer?.ToString() ?? "";
                }
            }

            // 3. Merged Action History
            var history = new List<dynamic>();
            foreach (var rec in allWithheldRecords)
            {
                var h = JsonConvert.DeserializeObject<List<dynamic>>(rec.History ?? "[]");
                if (h != null) history.AddRange(h);
            }

            var columns = new List<dynamic>
    {
        new { header = "S.No", accessorKey = "sno" },
        new { header = "Action Taker", accessorKey = "actionTaker" },
        new { header = "Action Taken", accessorKey = "actionTaken" },
        new { header = "Remarks", accessorKey = "remarks" },
        new { header = "Action Taken On", accessorKey = "actionTakenOn" },
    };

            int index = 1;
            List<dynamic> data = new List<dynamic>();
            foreach (var item in history)
            {
                data.Add(new
                {
                    sno = index,
                    actionTaker = item.officer,
                    actionTaken = item.status,
                    remarks = item.remarks,
                    actionTakenOn = item.actionTakenOn,
                });
                index++;
            }

            // 3b. Aggregate EVERY officer-uploaded file across all cycles
            var allOfficerFiles = new List<dynamic>();
            foreach (var rec in allWithheldRecords)
            {
                List<string> recFiles;
                try
                {
                    recFiles = JsonConvert.DeserializeObject<List<string>>(rec.Files ?? "[]") ?? new List<string>();
                }
                catch (JsonException ex)
                {
                    _logger.LogError($"Error parsing WithheldApplications.Files for WithheldId={rec.WithheldId}: {ex.Message}");
                    recFiles = new List<string>();
                }

                foreach (var f in recFiles)
                {
                    if (string.IsNullOrWhiteSpace(f)) continue;
                    allOfficerFiles.Add(new
                    {
                        fileName = f,
                        withheldId = rec.WithheldId,
                        withheldType = rec.Withheldtype,
                        isWithheld = rec.Iswithheld,
                        status = rec.Status,
                        cycleLabel = $"Cycle #{rec.WithheldId}"
                    });
                }
            }

            var applicationDetails = new ExpandoObject() as IDictionary<string, object>;
            var withheldDetails = new ExpandoObject() as IDictionary<string, dynamic>;

            if (displayRecord != null)
            {
                withheldDetails["withheldType"] = displayRecord.Withheldtype;
                withheldDetails["withheldReason"] = displayRecord.Withheldreason;
                withheldDetails["isWithheld"] = displayRecord.Iswithheld;
                withheldDetails["currentPlayer"] = displayRecord.Currentplayer!;
                withheldDetails["status"] = displayRecord.Status!;
                withheldDetails["files"] = JsonConvert.DeserializeObject<List<string>>(displayRecord.Files ?? "[]")!;
                withheldDetails["isFirstOfficer"] = isFirstOfficer;
            }

            if (citizenApplication?.Formdetails != null)
            {
                try
                {
                    var formDetails = JToken.Parse(citizenApplication.Formdetails);
                    var districtName = dbcontext.District
                        .FirstOrDefault(to => to.Districtid == Convert.ToInt32(GetFieldValue("District", formDetails)))?.Districtname ?? "N/A";

                    applicationDetails["applicantName"] = GetFieldValue("ApplicantName", formDetails) ?? "N/A";
                    applicationDetails["parentage"] = GetFieldValue("Parentage", formDetails) ?? "N/A";
                    applicationDetails["r/o"] = $"DISTRICT: {districtName}, ADDRESS: {GetFieldValue("PresentAddress", formDetails)}";
                }
                catch (JsonException) { }
            }

            bool recordExists = hasAnyRecord;
            bool canCreate = false;
            bool canChooseWithheldType = false;
            bool canChooseIsWithheld = false;

            if (withheldApplication == null)
            {
                canCreate = canWithhold || canDirectWithheld;
                canChooseWithheldType = true;
                canChooseIsWithheld = true;
                isFirstOfficer = true;
            }
            else
            {
                bool isCurrentPlayer = currentPlayerId == withheldApplication.Currentplayer;
                if (isCurrentPlayer)
                {
                    canCreate = true;
                    canChooseWithheldType = isFirstOfficer;
                    canChooseIsWithheld = isFirstOfficer;
                }
            }

            if (displayRecord != null)
            {
                withheldDetails["isFirstOfficer"] = isFirstOfficer;
            }

            // 4. Build action options
            var options = new List<dynamic>();
            if (withheldApplication != null && hasActiveRecord)
            {
                var workflowList = JsonConvert.DeserializeObject<List<dynamic>>(withheldApplication.Workflow ?? "[]");
                if (workflowList != null && workflowList.Count > 0 && currentPlayerId >= 0 && currentPlayerId < workflowList.Count)
                {
                    if (currentPlayerId > 0)
                    {
                        var prevOfficer = workflowList[currentPlayerId - 1];
                        options.Add(new { label = $"Return to {prevOfficer.designation}", value = "return" });
                    }

                    if (isLastPlayer || isSanctioningOfficer)
                    {
                        options.Add(new { label = "Approve", value = "approve" });
                    }
                    else if (currentPlayerId < workflowList.Count - 1 && (canWithhold || canDirectWithheld))
                    {
                        var nextOfficer = workflowList[currentPlayerId + 1];
                        options.Add(new { label = $"Forward to {nextOfficer.designation}", value = "forward" });
                    }

                    // ★ NEW: Add Reject option for active records, EXCEPT the locked-release case
                    // (isCurrentlyWithheldAndApproved) where the only legal action is to release.
                    if (!isCurrentlyWithheldAndApproved)
                    {
                        options.Add(new { label = "Reject Application", value = "reject" });
                    }
                }
            }
            else
            {
                if (canDirectWithheld && (isLastPlayer || isSanctioningOfficer))
                {
                    options.Add(new { label = "Approve", value = "approve" });
                }
                else if (canWithhold || canDirectWithheld)
                {
                    options.Add(new { label = "Forward", value = "forward" });
                }
            }

            // ────────────────────────────────────────────────────────────────────
            // DUPLICATE-PAYMENT GUARD
            // Only relevant when the current record is actively withheld + approved,
            // i.e. the only legal action is to release it.
            // ────────────────────────────────────────────────────────────────────
            bool canRelease = true;
            string? releaseBlockerRef = null;
            string? releaseBlockerMessage = null;

            if (isCurrentlyWithheldAndApproved && citizenApplication?.Formdetails != null)
            {
                try
                {
                    var formDetails = JToken.Parse(citizenApplication.Formdetails);
                    var accountNumber = (GetFieldValue("AccountNumber", formDetails) ?? "").Trim();

                    if (!string.IsNullOrWhiteSpace(accountNumber))
                    {
                        // Step 1 — other sanctioned applications sharing the same AccountNumber
                        var matchingRefs = dbcontext.Database
                            .SqlQueryRaw<string>(
                                @"SELECT ca.referencenumber AS ""Value""
                          FROM public.citizen_applications ca
                          WHERE ca.referencenumber <> {0}
                            AND ca.status = 'Sanctioned'
                            AND ca.formdetails_flat->>'AccountNumber' = {1}",
                                referenceNumber, accountNumber)
                            .ToList();

                        if (matchingRefs.Count > 0)
                        {
                            // Step 2 — which of those are ALSO withheld (active)?
                            var activelyWithheldRefs = dbcontext.WithheldApplications
                                .Where(wa => matchingRefs.Contains(wa.Referencenumber)
                                          && wa.Iswithheld == true
                                          && wa.Status != null
                                          && wa.Status.ToLower() == "approved")
                                .Select(wa => wa.Referencenumber)
                                .ToList()
                                .ToHashSet();

                            // Conflict = sanctioned on the same account but NOT withheld
                            var conflictingRefs = matchingRefs
                                .Where(r => !activelyWithheldRefs.Contains(r))
                                .ToList();

                            if (conflictingRefs.Count > 0)
                            {
                                canRelease = false;
                                releaseBlockerRef = conflictingRefs.First();
                                releaseBlockerMessage =
                                    $"Cannot release this application because another sanctioned application " +
                                    $"({string.Join(", ", conflictingRefs)}) with the same bank Account Number " +
                                    $"({accountNumber}) is currently active (not withheld). Releasing this one " +
                                    $"would result in duplicate payment.";
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error checking payment conflict for {Ref}", referenceNumber);
                }
            }

            return Json(new
            {
                status = true,
                application = withheldDetails,
                applicationDetails,
                canCreate,
                canChooseWithheldType,
                canChooseIsWithheld,
                options,
                data,
                columns,
                allOfficerFiles,
                recordExists,
                hasActiveRecord,
                canRemoveFromWithheld,
                isLastPlayer,
                currentPlayerId,
                canWithhold,
                canDirectWithheld,
                isWithholdingOfficer,
                isSanctioningOfficer,
                hasPendingReleaseRequest,
                pendingReleaseFromPlayer,
                isFirstOfficer,
                isNewRecordMode,
                canRelease,
                releaseBlockerRef,
                releaseBlockerMessage
            });
        }

        // === External web-service calls ============================================
        private async Task SendApiRequestAsync(string url, object payload, string headersJson)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                _logger.LogError("API call failed: URL is null or whitespace");
                return;
            }

            url = url.Trim();

            if (!Uri.IsWellFormedUriString(url, UriKind.Absolute))
            {
                _logger.LogError("Malformed URL: '{Url}' – not a valid absolute URI", url);
                return;
            }

            // Note: It is highly recommended to inject IHttpClientFactory instead of using 'new HttpClient()' 
            // to prevent socket exhaustion in high-traffic environments.
            using var client = new HttpClient();

            // Add headers from stored JSON array
            if (!string.IsNullOrWhiteSpace(headersJson))
            {
                var headersArray = JArray.Parse(headersJson);
                foreach (var item in headersArray)
                {
                    string key = item["key"]?.ToString()!;
                    string value = item["value"]?.ToString()!;
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    {
                        client.DefaultRequestHeaders.TryAddWithoutValidation(key, value);
                    }
                }
            }

            var json = JsonConvert.SerializeObject(payload);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            try
            {
                var response = await client.PostAsync(url, content);
                var responseBody = await response.Content.ReadAsStringAsync();

                _logger.LogInformation("API call to {Url} returned {StatusCode}: {Body}",
                    url, response.StatusCode, responseBody);

                response.EnsureSuccessStatusCode();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "API call to {Url} failed", url);
                throw;
            }
        }

        /// <summary>
        /// Generic, configuration-driven web-service dispatcher.
        /// Fires every ACTIVE Webservice row for the given service whose Onaction
        /// array contains <paramref name="eventName"/> (case-insensitive).
        /// The payload shape is built entirely from Fieldmappings[eventName] via
        /// MapServiceFieldsFromForm - changing what data is sent NEVER requires code changes.
        /// Failures are logged and swallowed so external APIs never break officer workflow.
        /// </summary>
        /// <param name="eventName">Lifecycle event: "AddBeneficiaries" | "Corrigendum" | "Withheld" | any custom configured event</param>


        private record ApiCallResult(int? StatusCode, string? ResponseBody, string? ResponseHeaders, bool Success, string? Error, long DurationMs);

        /// <summary>
        /// Sends the payload with retries (respecting webservice.Retryenabled, Maxattempts, Retrydelayseconds),
        /// writing one webservice_logs row per attempt. Logging failures are swallowed so they never
        /// affect the caller.
        /// </summary>
        private async Task SendApiRequestWithLoggingAsync(
      int webserviceId,
      int serviceId,
      string triggerName,
      string? referenceNumber,
      string url,
      string method,
      string headersJson,
      object payload,
      bool retryEnabled,
      int maxAttempts,
      int retryDelaySeconds)
        {
            Guid executionId = Guid.NewGuid();
            string requestBody = JsonConvert.SerializeObject(payload);
            int totalAttempts = retryEnabled ? Math.Max(1, maxAttempts) : 1;
            int delaySeconds = retryEnabled ? Math.Max(1, retryDelaySeconds) : 0;

            ApiCallResult? lastResult = null;
            bool lastEffectiveSuccess = false;
            string? lastEffectiveError = null;

            for (int attempt = 1; attempt <= totalAttempts; attempt++)
            {
                ApiCallResult result;

                if (string.IsNullOrWhiteSpace(url) ||
                    !Uri.IsWellFormedUriString(url, UriKind.Absolute))
                {
                    result = new ApiCallResult(null, null, null, false,
                        $"Malformed URL: '{url}'", 0);
                }
                else
                {
                    result = await ExecuteHttpAsync(url, method, headersJson, requestBody);
                }

                lastResult = result;

                // ── Evaluate real success: transport status AND response body ────────
                var (effectiveSuccess, effectiveError) = EvaluateApiResult(result);
                lastEffectiveSuccess = effectiveSuccess;
                lastEffectiveError = effectiveError;

                // ── Persist one row per attempt ─────────────────────────────────────
                try
                {
                    dbcontext.WebserviceLogs.Add(new WebserviceLogs
                    {
                        Executionid = executionId,
                        Webserviceid = webserviceId,
                        Serviceid = serviceId,
                        Triggername = triggerName,
                        Referencenumber = referenceNumber,
                        Attemptnumber = attempt,
                        Requesturl = url,
                        Requestmethod = method,
                        Requestheaders = headersJson,
                        Requestbody = requestBody,
                        Responsestatuscode = result.StatusCode,
                        Responseheaders = result.ResponseHeaders,
                        Responsebody = result.ResponseBody,
                        Issuccess = effectiveSuccess,         // ← real success, not just HTTP
                        Errormessage = effectiveError,        // ← real error from body if any
                        Durationms = result.DurationMs,
                        Createdat = DateTime.UtcNow
                    });
                    await dbcontext.SaveChangesAsync();
                }
                catch (Exception logEx)
                {
                    _logger.LogError(logEx,
                        "Failed to persist webservice_logs row | webservice={WsId} execution={ExecutionId} attempt={Attempt}",
                        webserviceId, executionId, attempt);
                }

                _logger.LogInformation(
                    "WS call ws={WsId} trigger={Trigger} attempt={Attempt}/{Total} → http={HttpStatus} success={Success} duration={Duration}ms execution={ExecutionId}",
                    webserviceId, triggerName, attempt, totalAttempts,
                    result.StatusCode?.ToString() ?? "N/A",
                    effectiveSuccess, result.DurationMs, executionId);

                if (effectiveSuccess)
                    return;

                if (attempt < totalAttempts)
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
            }

            if (!lastEffectiveSuccess)
            {
                _logger.LogWarning(
                    "All {Total} attempts failed | webservice={WsId} trigger={Trigger} execution={ExecutionId} lastHttp={HttpStatus} lastError={Error}",
                    totalAttempts, webserviceId, triggerName, executionId,
                    lastResult?.StatusCode?.ToString() ?? "N/A",
                    lastEffectiveError);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────────
        // Inspects both the HTTP transport result AND the response body to decide
        // whether the remote operation actually succeeded.
        //
        // Handles these API shapes:
        //   { "success": false, "Message": "...", "StatusCode": 500 }
        //   { "success": true }
        //   { "StatusCode": 500, "Message": "..." }   (no "success" flag)
        //   non-JSON bodies (plain text / HTML)       → falls back to HTTP status
        // ─────────────────────────────────────────────────────────────────────────────
        private static (bool Success, string? Error) EvaluateApiResult(ApiCallResult result)
        {
            // 1. Transport-level failure
            if (!result.Success)
            {
                return (false, result.Error
                    ?? (result.StatusCode.HasValue
                            ? $"HTTP {result.StatusCode}"
                            : "HTTP request failed"));
            }

            // 2. No body → trust the HTTP result
            if (string.IsNullOrWhiteSpace(result.ResponseBody))
                return (true, null);

            // 3. Inspect application-level envelope
            try
            {
                var root = JToken.Parse(result.ResponseBody);

                // ── Unwrap region envelope: { "KASHMIR": { success, StatusCode, ... } } ──
                JToken token = root;
                if (root is JObject obj
                    && obj["success"] == null
                    && obj["Success"] == null
                    && obj["StatusCode"] == null
                    && obj["statusCode"] == null)
                {
                    var firstObjectProp = obj.Properties()
                        .FirstOrDefault(p => p.Value is JObject);
                    if (firstObjectProp != null)
                        token = firstObjectProp.Value;
                }

                // Shape A: explicit success flag (bool or "true"/"false" string)
                var successProp = token["success"] ?? token["Success"];
                if (successProp != null)
                {
                    bool isSuccess = successProp.Type == JTokenType.Boolean
                        ? successProp.Value<bool>()
                        : !string.Equals(successProp.ToString(), "false", StringComparison.OrdinalIgnoreCase);

                    if (!isSuccess)
                    {
                        var msg = token["Message"]?.ToString()
                               ?? token["message"]?.ToString()
                               ?? token["error"]?.ToString()
                               ?? "Remote API reported success=false";

                        var inner = token["StatusCode"]?.ToString()
                                 ?? token["statusCode"]?.ToString();

                        return (false, string.IsNullOrEmpty(inner) ? msg : $"[{inner}] {msg}");
                    }
                }

                // Shape B: explicit application StatusCode >= 400
                var statusProp = token["StatusCode"] ?? token["statusCode"];
                if (statusProp != null
                    && int.TryParse(statusProp.ToString(), out var appStatus)
                    && appStatus >= 400)
                {
                    var msg = token["Message"]?.ToString()
                           ?? token["message"]?.ToString()
                           ?? "Remote API error";

                    return (false, $"[{appStatus}] {msg}");
                }
            }
            catch (Newtonsoft.Json.JsonException)
            {
                // Not JSON — fall back to HTTP result
            }

            return (true, null);
        }

        /// <summary>
        /// Pure HTTP call. No DB writes, no logging beyond ILogger. Returns a result
        /// object; never throws (exceptions are turned into a failure result).
        /// </summary>
        private async Task<ApiCallResult> ExecuteHttpAsync(
            string url, string method, string headersJson, string requestBody)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // Prefer IHttpClientFactory in production; shown here to match existing style.
                using var client = new HttpClient();

                // Headers
                if (!string.IsNullOrWhiteSpace(headersJson))
                {
                    try
                    {
                        var headersArray = JArray.Parse(headersJson);
                        foreach (var item in headersArray)
                        {
                            string key = item["key"]?.ToString()!;
                            string value = item["value"]?.ToString()!;
                            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                                client.DefaultRequestHeaders.TryAddWithoutValidation(key, value);
                        }
                    }
                    catch (Exception hdrEx)
                    {
                        _logger.LogWarning(hdrEx, "Failed to parse headers JSON for {Url}", url);
                    }
                }

                using var content = new StringContent(requestBody, Encoding.UTF8, "application/json");
                using var request = new HttpRequestMessage(new HttpMethod(method), url) { Content = content };
                using var response = await client.SendAsync(request);

                string responseBody = await response.Content.ReadAsStringAsync();
                string responseHeaders = string.Join("\n",
                    response.Headers
                            .Concat(response.Content.Headers)
                            .Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));

                sw.Stop();

                return new ApiCallResult(
                    (int)response.StatusCode,
                    responseBody,
                    responseHeaders,
                    response.IsSuccessStatusCode,
                    response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}",
                    sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new ApiCallResult(null, null, null, false, ex.Message, sw.ElapsedMilliseconds);
            }
        }

        public async Task DispatchWebServicesAsync(string eventName, JObject? formDetailsObj, JArray workflowJson, object entityObject, int serviceId, Func<JObject, JObject>? payloadTransform = null, bool wrapPayloadInArray = false)
        {
            try
            {
                var webServices = await dbcontext.Webservice
                    .Where(ws => ws.Serviceid == serviceId && ws.Isactive)
                    .ToListAsync();

                if (webServices.Count == 0)
                {
                    _logger.LogInformation(
                        "No active web services for service {ServiceId} (event {Event})",
                        serviceId, eventName);
                    return;
                }

                string? referenceNumber = ExtractReferenceNumber(entityObject);

                foreach (var ws in webServices)
                {
                    try
                    {
                        var onActions = JsonConvert.DeserializeObject<List<string>>(ws.Onaction ?? "[]")
                                        ?? new List<string>();

                        bool matches = onActions.Any(a =>
                            string.Equals(a, eventName, StringComparison.OrdinalIgnoreCase));

                        if (!matches)
                        {
                            _logger.LogDebug(
                                "Web service '{Name}' skipped for event '{Event}' (onactions: {Actions})",
                                ws.Webservicename, eventName, string.Join(",", onActions));
                            continue;
                        }

                        var mappings = JObject.Parse(ws.Fieldmappings ?? "{}");

                        // 1. Preferred: event-keyed wrapper { "EVENT_NAME": { ...fields... } }
                        JToken? mapping = mappings.Properties()
                            .FirstOrDefault(p => string.Equals(p.Name, eventName, StringComparison.OrdinalIgnoreCase))
                            ?.Value;

                        // 2. Fallback: flat mapping { "Field1": {...}, "Field2": {...} } with no event wrapper
                        bool usedFlatFallback = false;
                        if (mapping == null && LooksLikeFlatFieldMapping(mappings))
                        {
                            mapping = mappings;
                            usedFlatFallback = true;
                        }

                        if (mapping == null)
                        {
                            _logger.LogWarning(
                                "Web service '{Name}' listens on '{Event}' but Fieldmappings has no '{Event}' node and is not a flat field mapping. Skipping.",
                                ws.Webservicename, eventName, eventName);
                            continue;
                        }

                        // Apiendpoint is sometimes stored as a quoted JSON string
                        string endpoint = ws.Apiendpoint?.Trim() ?? "";
                        if (endpoint.StartsWith("\""))
                            endpoint = JsonConvert.DeserializeObject<string>(endpoint) ?? "";

                        if (string.IsNullOrWhiteSpace(endpoint))
                        {
                            _logger.LogWarning("Web service '{Name}' has empty endpoint. Skipping.", ws.Webservicename);
                            continue;
                        }

                        // Build payload from config
                        JToken? payload = MapServiceFieldsFromForm(formDetailsObj, mapping, workflowJson, entityObject, dbcontext);

                        if (payload == null)
                        {
                            _logger.LogWarning(
                                "Web service '{Name}' event '{Event}' produced an empty payload — skipping dispatch.",
                                ws.Webservicename, eventName);
                            continue;
                        }

                        // Apply payload transform regardless of whether the mapper returned
                        // an object or an array-of-one (nested configs are wrapped in an array).
                        if (payloadTransform != null)
                        {
                            if (payload is JObject payloadObj)
                            {
                                payload = payloadTransform(payloadObj);
                            }
                            else if (payload is JArray payloadArr)
                            {
                                // Apply in-place to every JObject inside the array
                                foreach (var item in payloadArr.OfType<JObject>())
                                {
                                    payloadTransform(item);   // mutates in place; return value ignored
                                }
                            }
                        }

                        object outgoing = wrapPayloadInArray ? new JArray(payload) : payload;

                        _logger.LogInformation(
                            "Dispatching web service '{Name}' | event={Event} | mappingShape={Shape} | endpoint={Endpoint}",
                            ws.Webservicename, eventName,
                            usedFlatFallback ? "flat" : "event-keyed",
                            endpoint);

                        await SendApiRequestWithLoggingAsync(
                            webserviceId: ws.Id,
                            serviceId: serviceId,
                            triggerName: eventName,
                            referenceNumber: referenceNumber,
                            url: endpoint,
                            method: "POST",
                            headersJson: ws.Headers ?? "[]",
                            payload: outgoing,
                            retryEnabled: ws.Retryenabled,
                            maxAttempts: ws.Maxattempts,
                            retryDelaySeconds: ws.Retrydelayseconds);
                    }
                    catch (Exception exPerService)
                    {
                        _logger.LogError(exPerService,
                            "Web service '{Name}' failed for event '{Event}' (service {ServiceId})",
                            ws.Webservicename, eventName, serviceId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Web-service dispatch failed for event '{Event}' (service {ServiceId})",
                    eventName, serviceId);
            }
        }

        private static string? ExtractReferenceNumber(object entityObject) => entityObject switch
        {
            CitizenApplications ca => ca.Referencenumber,
            Corrigendum c => c.Referencenumber,
            WithheldApplications w => w.Referencenumber,
            _ => null
        };

        // === Digital signing and PDF text location =================================
        private string SignXml(string strxml)
        {
            try
            {
                var xmlDoc = new XmlDocument { PreserveWhitespace = true };
                xmlDoc.LoadXml(strxml);

                var certPath = Path.Combine(_webHostEnvironment.WebRootPath, _config["Certificate:CertPath"] ?? throw new InvalidOperationException("Certificate:CertPath not configured"));
                var certPassword = _config["Certificate:CertPassword"] ?? throw new InvalidOperationException("Certificate:CertPassword not configured");
                _logger.LogDebug("Loading certificate from {CertPath}", certPath);
                if (!System.IO.File.Exists(certPath))
                {
                    _logger.LogError("Certificate file not found at {CertPath}", certPath);
                    throw new FileNotFoundException("Certificate file not found", certPath);
                }
                using var cert = X509CertificateLoader.LoadPkcs12FromFile(certPath, certPassword, X509KeyStorageFlags.EphemeralKeySet);

                _logger.LogDebug("Certificate loaded: Subject={Subject}, HasPrivateKey={HasPrivateKey}", cert.Subject, cert.HasPrivateKey);

                var signedXml = new SignedXml(xmlDoc) { SigningKey = cert.GetRSAPrivateKey() ?? throw new InvalidOperationException("No private key") };
                var reference = new Reference { Uri = "" };
                reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
                signedXml.AddReference(reference);

                var keyInfo = new KeyInfo();
                keyInfo.AddClause(new KeyInfoX509Data(cert));
                signedXml.KeyInfo = keyInfo;
                signedXml.ComputeSignature();

                var xmlDigitalSignature = signedXml.GetXml();
                xmlDoc.DocumentElement?.AppendChild(xmlDoc.ImportNode(xmlDigitalSignature, true));

                return xmlDoc.InnerXml;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in SignXml: {Message}", ex.Message);
                throw;
            }
        }

        private async Task<(string DocumentHash, byte[] PreparedPdf)> GetDocumentHashAsync(Stream inputStream, string userName, string signPos, int pageNo)
        {
            try
            {
                _logger.LogDebug("Processing PDF for hash, page: {PageNo}, position: {SignPos}", pageNo, signPos);
                if (signPos != "1" && signPos != "2")
                {
                    _logger.LogWarning("Invalid sign position: {SignPos}", signPos);
                    throw new ArgumentException("Sign position must be '1' (Left) or '2' (Right)");
                }

                inputStream.Position = 0;
                _logger.LogDebug("Creating PdfReader with input stream of length: {Length}, CanRead: {CanRead}", inputStream.Length, inputStream.CanRead);
                if (!inputStream.CanRead)
                {
                    _logger.LogError("Input PDF stream is not readable");
                    throw new InvalidOperationException("Input PDF stream is not readable");
                }

                using var pdfReader = new PdfReader(inputStream);
                using var tempOutputStream = new MemoryStream();
                var stampingProps = new StampingProperties().UseAppendMode();
                _logger.LogDebug("Creating PdfSigner");

                var signer = new PdfSigner(pdfReader, tempOutputStream, stampingProps);
                var pdfDoc = signer.GetDocument();
                _logger.LogDebug("PDF has {TotalPages} pages", pdfDoc.GetNumberOfPages());
                if (pageNo < 1 || pageNo > pdfDoc.GetNumberOfPages())
                {
                    _logger.LogWarning("Invalid page number: {PageNo}, total pages: {TotalPages}", pageNo, pdfDoc.GetNumberOfPages());
                    pdfReader.Close();
                    throw new ArgumentException($"Invalid page number: {pageNo}. PDF has {pdfDoc.GetNumberOfPages()} pages.");
                }

                float[] coordinates = FindTextCoordinates(pdfDoc, "ISSUING AUTHORITY", pageNo);
                float xPos, yPos, signatureWidth = 200f, signatureHeight = 50f;
                if (coordinates != null)
                {
                    _logger.LogDebug("Found 'ISSUING AUTHORITY' at coordinates: X={X}, Y={Y}", coordinates[0], coordinates[1]);
                    xPos = coordinates[0];
                    yPos = coordinates[1] + 10;
                }
                else
                {
                    _logger.LogWarning("Text 'ISSUING AUTHORITY' not found, using default position");
                    var page = pdfDoc.GetPage(pageNo);
                    var pageSize = page.GetPageSize();
                    float margin = 20f;
                    xPos = signPos == "2" ? pageSize.GetWidth() - signatureWidth - margin : margin;
                    yPos = margin;
                }

                var rect = new Rectangle(xPos, yPos, signatureWidth, signatureHeight);
                _logger.LogDebug("Signature rectangle: {Rect}", rect);

                var appearance = new SignatureFieldAppearance("Signature1")
                    .SetContent($"Signed By: {userName}\nDate: {DateTime.Now:yyyy-MM-dd}")
                    .SetFontSize(10f)
                    .SetInteractive(false);
                signer.SetFieldName("Signature1");
                signer.SetPageNumber(pageNo);
                signer.SetPageRect(rect);
                signer.SetReason("Document Approval");
                signer.SetLocation("India");
                signer.SetSignatureCreator(userName);
                signer.SetSignatureAppearance((SignatureFieldAppearance)appearance);

                var signatureField = signer.GetSignatureField();
                if (signatureField != null)
                {
                    signatureField.SetReuseAppearance(false);
                    _logger.LogDebug("Signature field configured: {FieldName}", signatureField.GetFieldName());
                }

                var external = new BlankSignatureContainer(PdfName.Adobe_PPKLite, PdfName.Adbe_pkcs7_detached);
                _logger.LogDebug("Preparing PDF with external container, estimated size: 16384");

                await Task.Run(() => signer.SignExternalContainer(external, 16384));

                var preparedPdf = tempOutputStream.ToArray();
                _logger.LogDebug("Prepared PDF bytes length: {Length}", preparedPdf.Length);

                var data = await external.GetDataAsync() ?? throw new InvalidOperationException("No hash data");
                _logger.LogDebug("Extracted data for hashing, length: {Length}", data.Length);
                using var sha256 = SHA256.Create();
                var hashBytes = sha256.ComputeHash(data);
                var hash = BitConverter.ToString(hashBytes).Replace("-", "").ToLower();
                _logger.LogInformation("Generated document hash: {Hash}", hash);

                return (hash, preparedPdf);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetDocumentHashAsync: {Message}", ex.Message);
                throw;
            }
        }

        private void EmbedSignature(string xmlResponse, Stream pdfStream)
        {
            try
            {
                if (!pdfStream.CanRead || !pdfStream.CanWrite)
                {
                    _logger.LogError("PDF stream is not readable or writable.");
                    throw new InvalidOperationException("PDF stream is not readable or writable.");
                }

                var xmlDoc = new XmlDocument();
                xmlDoc.LoadXml(xmlResponse);
                var signatureNode = xmlDoc.SelectSingleNode("//DocSignature");
                if (signatureNode == null)
                    throw new InvalidOperationException("No DocSignature found in response XML.");

                var sigBytes = Convert.FromBase64String(signatureNode.InnerText);
                _logger.LogDebug("Signature bytes length: {Length}", sigBytes.Length);

                pdfStream.Position = 0;
                using (MemoryStream inputStream = new MemoryStream())
                {
                    pdfStream.CopyTo(inputStream);
                    inputStream.Position = 0;

                    using (var outputStream = new MemoryStream())
                    using (var reader = new PdfReader(inputStream))
                    using (var writer = new PdfWriter(outputStream))
                    {
                        reader.SetCloseStream(false);
                        writer.SetCloseStream(false);

                        using (var pdfDoc = new PdfDocument(reader, writer))
                        {
                            var external = new ExternalSignatureContainer(sigBytes);
                            PdfSigner.SignDeferred(pdfDoc, "Signature1", outputStream, external);
                        }

                        outputStream.Position = 0;
                        pdfStream.SetLength(0);
                        outputStream.CopyTo(pdfStream);
                        pdfStream.Position = 0;
                    }
                }

                _logger.LogInformation("Successfully embedded signature into PDF stream.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to embed signature: {Message}", ex.Message);
                throw new InvalidOperationException($"Failed to embed signature: {ex.Message}", ex);
            }
        }

        private float[] FindTextCoordinates(PdfDocument pdfDoc, string targetText, int pageNumber)
        {
            var page = pdfDoc.GetPage(pageNumber);
            if (page == null)
            {
                _logger.LogWarning("Page {PageNumber} not found in PDF.", pageNumber);
                return null!;
            }

            var rect = PdfTextLocator.GetTextCoordinates(page, targetText);
            if (rect != null)
            {
                _logger.LogDebug("Found '{TargetText}' at X={X}, Y={Y}", targetText, rect.GetX(), rect.GetY());
                return new float[] { rect.GetX(), rect.GetY() };
            }

            _logger.LogWarning("Text '{TargetText}' not found on page {PageNumber}", targetText, pageNumber);
            return null!;
        }

        private class PdfTextLocator : LocationTextExtractionStrategy
        {
            public string TextToSearchFor { get; set; }
            public List<TextChunk> ResultCoordinates { get; set; }

            public static Rectangle GetTextCoordinates(PdfPage page, string s)
            {
                PdfTextLocator strat = new PdfTextLocator(s);
                PdfTextExtractor.GetTextFromPage(page, strat);
                foreach (TextChunk c in strat.ResultCoordinates)
                {
                    if (c.Text == s)
                        return c.ResultCoordinates;
                }
                return null!;
            }

            public PdfTextLocator(string textToSearchFor)
            {
                this.TextToSearchFor = textToSearchFor;
                ResultCoordinates = new List<TextChunk>();
            }

            public override void EventOccurred(IEventData data, EventType type)
            {
                if (!type.Equals(EventType.RENDER_TEXT))
                    return;

                TextRenderInfo renderInfo = (TextRenderInfo)data;
                IList<TextRenderInfo> text = renderInfo.GetCharacterRenderInfos();
                for (int i = 0; i < text.Count; i++)
                {
                    if (text[i].GetText() == TextToSearchFor[0].ToString())
                    {
                        string word = "";
                        for (int j = i; j < i + TextToSearchFor.Length && j < text.Count; j++)
                        {
                            word = word + text[j].GetText();
                        }

                        if (word == TextToSearchFor)
                        {
                            float startX = text[i].GetBaseline().GetStartPoint().Get(0);
                            float startY = text[i].GetBaseline().GetStartPoint().Get(1);
                            float endX = text[i + TextToSearchFor.Length - 1].GetAscentLine().GetEndPoint().Get(0);
                            float endY = text[i + TextToSearchFor.Length - 1].GetAscentLine().GetEndPoint().Get(1);
                            Rectangle rect = new Rectangle(startX, startY, endX - startX, endY - startY);
                            ResultCoordinates.Add(new TextChunk(word, rect));
                        }
                    }
                }
            }
        }

        private class TextChunk
        {
            public string Text { get; set; }
            public Rectangle ResultCoordinates { get; set; }

            public TextChunk(string s, Rectangle r)
            {
                Text = s;
                ResultCoordinates = r;
            }
        }

        private bool CheckESignUserName(string xml)
        {
            try
            {
                var xmlDoc = new XmlDocument();
                xmlDoc.LoadXml(xml);
                var userCertNode = xmlDoc.SelectSingleNode("//UserX509Certificate");
                if (userCertNode == null || string.IsNullOrEmpty(userCertNode.InnerText))
                {
                    _logger.LogWarning("No UserX509Certificate found in XML response");
                    throw new InvalidOperationException("No certificate found in XML response");
                }

                var txnNode = xmlDoc.SelectSingleNode("/EsignResp/@txn");
                var txnId = txnNode?.Value ?? "";
                if (string.IsNullOrEmpty(txnId))
                {
                    _logger.LogWarning("No transaction ID found in XML response");
                    throw new InvalidOperationException("No transaction ID found in XML response");
                }
                _logger.LogDebug("Extracted transaction ID: {TxnId}", txnId);

                string expectedUserName = "Person One Name";
                _logger.LogDebug("Retrieved username for txn {TxnId}: {ExpectedUserName}", txnId, expectedUserName);

                var userCertBytes = Convert.FromBase64String(userCertNode.InnerText);
                using var cert = X509CertificateLoader.LoadPkcs12(userCertBytes, null, X509KeyStorageFlags.EphemeralKeySet);

                _logger.LogInformation("Certificate details: Subject={Subject}, FriendlyName={FriendlyName}, Thumbprint={Thumbprint}, Issuer={Issuer}",
                    cert.Subject, cert.FriendlyName, cert.Thumbprint, cert.Issuer);

                string certCN = cert.Subject.Split(new[] { ", " }, StringSplitOptions.None)
                    .FirstOrDefault(part => part.StartsWith("CN="))?.Substring(3) ?? "";
                _logger.LogDebug("Extracted CN from certificate: {CertCN}", certCN);

                var nameParts = expectedUserName.ToLower().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool isValidCN = !string.IsNullOrEmpty(certCN) && nameParts.Any(part => certCN.ToLower().Contains(part));
                _logger.LogDebug("CN validation result: isValidCN={IsValidCN}, CN={CertCN}, Expected={ExpectedUserName}", isValidCN, certCN, expectedUserName);
                if (!isValidCN)
                {
                    _logger.LogWarning("Certificate CN '{CertCN}' does not match expected username '{ExpectedUserName}'", certCN, expectedUserName);
                }

                string expectedIssuer = "Test C-DAC Sub CA for eKYC 2022";
                bool isValidIssuer = !string.IsNullOrEmpty(cert.Issuer) && cert.Issuer.Contains(expectedIssuer, StringComparison.OrdinalIgnoreCase);
                _logger.LogDebug("Issuer validation result: isValidIssuer={IsValidIssuer}, Issuer={Issuer}, Expected={ExpectedIssuer}", isValidIssuer, cert.Issuer, expectedIssuer);
                if (!isValidIssuer)
                {
                    _logger.LogWarning("Certificate issuer '{Issuer}' does not contain expected '{ExpectedIssuer}'", cert.Issuer, expectedIssuer);
                }

                bool isValid = isValidCN && isValidIssuer;
                if (isValid)
                {
                    _logger.LogInformation("Certificate validation successful for user: {ExpectedUserName}", expectedUserName);
                }
                else
                {
                    _logger.LogWarning("Certificate validation failed: CNMatch={IsValidCN}, IssuerValid={IsValidIssuer}", isValidCN, isValidIssuer);
                    throw new InvalidOperationException($"Certificate validation failed: CN='{certCN}', Expected='{expectedUserName}', Issuer='{cert.Issuer}'");
                }

                return isValid;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to verify user certificate: {Message}", ex.Message);
                throw new InvalidOperationException($"Failed to verify user certificate: {ex.Message}", ex);
            }
        }

        private class BlankSignatureContainer : IExternalSignatureContainer
        {
            private readonly PdfName _filter;
            private readonly PdfName _subFilter;
            private byte[]? _data;

            public BlankSignatureContainer(PdfName filter, PdfName subFilter)
            {
                _filter = filter;
                _subFilter = subFilter;
            }

            public async Task<byte[]?> GetDataAsync()
            {
                return await Task.FromResult(_data);
            }

            public byte[] Sign(Stream data)
            {
                using var memoryStream = new MemoryStream();
                data.CopyTo(memoryStream);
                _data = memoryStream.ToArray();
                return [];
            }

            public void ModifySigningDictionary(PdfDictionary signDic)
            {
                signDic.Put(PdfName.Filter, _filter);
                signDic.Put(PdfName.SubFilter, _subFilter);
            }
        }

        private class ExternalSignatureContainer : IExternalSignatureContainer
        {
            private readonly byte[] _signature;

            public ExternalSignatureContainer(byte[] signature)
            {
                _signature = signature;
            }

            public async Task<byte[]?> GetDataAsync()
            {
                return await Task.FromResult<byte[]?>(null);
            }

            public byte[] Sign(Stream data)
            {
                return _signature;
            }

            public void ModifySigningDictionary(PdfDictionary signDic)
            {
                signDic.Put(PdfName.Filter, PdfName.Adobe_PPKLite);
                signDic.Put(PdfName.SubFilter, PdfName.Adbe_pkcs7_detached);
            }
        }
    }
}
