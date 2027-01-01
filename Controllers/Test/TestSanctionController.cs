using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;
using SahayataNidhi.Models.Test;
using SahayataNidhi.Services;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>
    /// Test sandbox: the sanction-letter part of the officer workflow, same steps as the real one.
    ///   GetSanctionLetter → builds the letter from the service's "Sanction" letter template and stores it
    ///   UpdatePdf         → stores the DSC-signed letter
    ///   DisplayFile       → serves it
    /// Everything is stored in userdocuments_test; the real userdocuments table is only ever READ
    /// (DisplayFile falls back to it so citizen documents of test applications can still be viewed).
    /// </summary>
    [TestSandbox]
    [Route("Sandbox/[action]")]
    public class TestSanctionController(SwdjkContext db, IReferenceDataService referenceData, IConfiguration config, IWebHostEnvironment env) : Controller
    {
        private readonly TestDbContext tdb = new(config);

        protected override void Dispose(bool disposing)
        {
            if (disposing) tdb.Dispose();
            base.Dispose(disposing);
        }

        private OfficerDetailsModal? GetOfficer()
        {
            if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int uid)) return null;
            return db.Database
                .SqlQueryRaw<OfficerDetailsModal>("SELECT * FROM get_officer_details({0})", uid)
                .AsEnumerable()
                .FirstOrDefault();
        }

        private static string LetterFileName(string applicationId) => applicationId.Replace("/", "_") + "_SanctionLetter.pdf";

        private async Task SaveLetterAsync(string fileName, byte[] data)
        {
            var existing = await tdb.UserdocumentsTest.FirstOrDefaultAsync(f => f.Filename == fileName);
            if (existing != null)
            {
                existing.Filedata = data;
                existing.Filesize = data.Length;
                existing.Filetype = "application/pdf";
                existing.Updatedat = DateTime.Now;
            }
            else
            {
                tdb.UserdocumentsTest.Add(new UserdocumentsTest
                {
                    Filename = fileName,
                    Filedata = data,
                    Filesize = data.Length,
                    Filetype = "application/pdf",
                    Documenttype = "document",
                    Updatedat = DateTime.Now
                });
            }
            await tdb.SaveChangesAsync();
        }

        // ---------------------------------------------------------------- GetSanctionLetter
        [Authorize(Roles = "Officer")]
        [HttpGet]
        public async Task<IActionResult> GetSanctionLetter(string applicationId)
        {
            var officer = GetOfficer();
            if (officer == null) return Json(new { status = false, response = "Officer not found." });

            var app = await tdb.CitizenApplicationsTest.FirstOrDefaultAsync(a => a.Referencenumber == applicationId);
            if (app == null) return Json(new { status = false, response = "Application not found." });

            var lettersJson = db.Services.FirstOrDefault(s => s.Serviceid == Convert.ToInt32(app.Serviceid))?.Letters;
            if (string.IsNullOrWhiteSpace(lettersJson))
                return Json(new { status = false, response = "No letter template is configured for this service." });

            JObject letters;
            try { letters = JObject.Parse(lettersJson); }
            catch { return Json(new { status = false, response = "The service's letter template is not valid JSON." }); }

            if (letters["Sanction"] is not JObject sanction)
                return Json(new { status = false, response = "This service has no Sanction letter template." });

            var tableFields = sanction["tableFields"] as JArray ?? [];
            string letterFor = sanction["letterFor"]?.ToString() ?? "";
            string information = sanction["information"]?.ToString() ?? "";

            JObject formData;
            try { formData = JObject.Parse(app.Formdetails ?? "{}"); }
            catch { formData = new JObject(); }

            var pdfFields = new Dictionary<string, string>();
            foreach (var item in tableFields.OfType<JObject>())
            {
                var (label, value) = GetFormattedValue(item, formData);
                pdfFields[label] = value;
            }

            byte[] pdf = TestSanctionPdf.Build(
                pdfFields, letterFor, information,
                officer.Role, officer.AccessLevel, GetAreaName(officer.AccessLevel, officer.AccessCode),
                applicationId,
                Path.Combine(env.WebRootPath, "assets", "images", "emblem.png"));

            string fileName = LetterFileName(applicationId);
            await SaveLetterAsync(fileName, pdf);

            return Json(new { status = true, path = fileName });
        }

        // ---------------------------------------------------------------- UpdatePdf
        [Authorize(Roles = "Officer")]
        [HttpPost]
        public async Task<IActionResult> UpdatePdf([FromForm] IFormCollection form)
        {
            if (form == null || !form.Files.Any() || string.IsNullOrEmpty(form["applicationId"]))
                return BadRequest(new { status = false, response = "Missing form data." });

            var signedPdf = form.Files["signedPdf"];
            var applicationId = form["applicationId"].ToString();
            if (signedPdf == null || signedPdf.Length == 0)
                return BadRequest(new { status = false, response = "No file uploaded." });

            try
            {
                using var ms = new MemoryStream();
                await signedPdf.CopyToAsync(ms);

                string fileName = LetterFileName(applicationId);
                await SaveLetterAsync(fileName, ms.ToArray());
                return Json(new { status = true, path = fileName });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { status = false, response = $"An error occurred while updating the sanction letter: {ex.Message}" });
            }
        }

        // ---------------------------------------------------------------- DisplayFile
        // Anonymous, exactly like Base/DisplayFile (the PDF viewer probes it with a plain HEAD request).
        [AllowAnonymous]
        [HttpGet]
        [HttpHead]
        public async Task<IActionResult> DisplayFile(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return NotFound("File not found.");

            string type;
            byte[] data;

            var testFile = await tdb.UserdocumentsTest.AsNoTracking().FirstOrDefaultAsync(f => f.Filename == fileName);
            if (testFile != null)
            {
                type = testFile.Filetype;
                data = testFile.Filedata;
            }
            else
            {
                // Citizen uploads of test applications live in the real table (read-only here).
                var realFile = await db.Userdocuments.AsNoTracking().FirstOrDefaultAsync(f => f.Filename == fileName);
                if (realFile == null) return NotFound("File not found.");
                type = realFile.Filetype;
                data = realFile.Filedata;
            }

            if (!type.StartsWith("image/") && type != "application/pdf")
                return BadRequest("File is not an image or PDF.");

            return File(data, type);
        }

        // ================================================================ helpers (copies of the officer-side ones)

        /// <summary>Copy of OfficerController.GetFormattedValue: fills "{0} {1}" templates from form fields.</summary>
        private (string Label, string Value) GetFormattedValue(JObject item, JObject data)
        {
            string label = item["label"]?.ToString() ?? "[No Label]";
            string fmt = item["transformString"]?.ToString() ?? "{0}";

            if (!Regex.IsMatch(fmt, @"\{\d+\}"))
                return (label, fmt);

            var rawValues = (item["selectedFields"] as JArray ?? [])
                .Select(sf =>
                {
                    var name = sf?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(name)) return "";

                    var fieldObj = FormJsonHelper.FindFieldRecursively(data, name);
                    string value = "";
                    if (fieldObj != null)
                    {
                        value = ExtractValueWithSpecials(fieldObj, name);
                        if (DateTime.TryParseExact(value, new[] { "yyyy-MM-dd", "dd MMM yyyy hh:mm:ss tt" },
                                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
                            value = dt.ToString("dd MMM yyyy");
                    }
                    return string.IsNullOrWhiteSpace(value) ? "" : value;
                })
                .ToList();

            var tokens = Regex.Split(fmt, @"(\{\d+\})").Where(t => !string.IsNullOrEmpty(t)).ToList();
            var outputParts = new List<string>();
            string literalAccumulator = "";

            foreach (var token in tokens)
            {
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
            return (label, result);
        }

        /// <summary>Copy of OfficerController.ExtractValueWithSpecials: ids → names.</summary>
        private string ExtractValueWithSpecials(JObject fieldObj, string fieldName)
        {
            var tok = fieldObj["value"] ?? fieldObj["File"] ?? fieldObj["Enclosure"];
            if (tok == null) return "";

            var s = tok.ToString();
            if (fieldName.Contains("District", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int did))
                return referenceData.GetDistrictName(did);

            if (fieldName.Equals("Tehsil", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int tid))
                return db.Tswotehsil.FirstOrDefault(m => m.Tehsilid == tid)?.Tehsilname ?? "";

            if (fieldName.EndsWith("Tehsil", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int Tid))
                return db.Tehsil.FirstOrDefault(m => m.Tehsilid == Tid)?.Tehsilname ?? "";

            if (fieldName.Contains("Muncipality", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int mid))
                return db.Muncipalities.FirstOrDefault(m => m.Muncipalityid == mid)?.Muncipalityname ?? "";

            if (fieldName.Contains("Block", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int bid))
                return db.Blocks.FirstOrDefault(m => m.Blockid == bid)?.Blockname ?? "";

            if (fieldName.Contains("Ward", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int wid))
                return db.Wards.FirstOrDefault(m => m.Wardcode == wid)?.Wardno.ToString() ?? "";

            if (fieldName.Contains("Village", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int vid))
                return db.Villages.FirstOrDefault(m => m.Villageid == vid)?.Villagename ?? "";

            if (fieldName.Contains("BankName", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int bankId))
                return db.Bank.FirstOrDefault(b => b.Id == bankId)?.Bankname ?? "Unknown Bank";

            return s;
        }

        /// <summary>Copy of PdfService.GetArreaName.</summary>
        private string GetAreaName(string? accessLevel, int? accessCode)
        {
            return accessLevel switch
            {
                "Tehsil" => db.Tswotehsil.FirstOrDefault(t => t.Tehsilid == accessCode)?.Tehsilname ?? "",
                "District" => db.District.FirstOrDefault(t => t.Districtid == accessCode)?.Districtname ?? "",
                "Division" => accessCode == 1 ? "Jammu" : "Kashmir",
                _ => ""
            };
        }
    }
}
