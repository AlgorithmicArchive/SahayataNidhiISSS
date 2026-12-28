using System.Diagnostics;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using Newtonsoft.Json;

using SahayataNidhi.Models;             // ErrorViewModel
using SahayataNidhi.Models.Entities;   // SwdjkContext
using SendEmails;                       // EmailSender
using FaceRecognitionDotNet;

using System.Drawing;

namespace SahayataNidhi.Controllers
{

    public partial class HomeController(ILogger<HomeController> logger, SwdjkContext dbContext, OtpStore otpStore, EmailSender emailSender, UserHelperFunctions helper, PdfService pdfService, IConfiguration configuration, IAuditLogService auditService, SessionRepository sessionRepo, IHttpClientFactory httpClientFactory, IMemoryCache memoryCache, IHubContext<SessionHub> hubContext, RsaKeyService rsaService) : Controller
    {
        private readonly ILogger<HomeController> _logger = logger;
        private readonly SwdjkContext _dbContext = dbContext;
        private readonly OtpStore _otpStore = otpStore;
        private readonly EmailSender _emailSender = emailSender;
        private readonly UserHelperFunctions _helper = helper;
        private readonly PdfService _pdfService = pdfService;
        private readonly IConfiguration _configuration = configuration;
        private readonly IAuditLogService _auditService = auditService;
        private readonly SessionRepository _sessionRepo = sessionRepo;
        private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
        private readonly IMemoryCache _memoryCache = memoryCache;
        private readonly IHubContext<SessionHub> _hubContext = hubContext;
        private readonly RsaKeyService _rsaService = rsaService;
        public override void OnActionExecuted(ActionExecutedContext context)
        {
            base.OnActionExecuted(context);
            ViewData["Usertype"] = "";
        }

        // JAN PARICHAY SETUP
        public async Task<bool> ValidateToken(UserSignature userSignature)
        {
            var client = _httpClientFactory.CreateClient();
            var clientToken = userSignature.ClientToken; // From payload
            var sessionId = userSignature.SessionId; // From payload (Post Login Session Id)
            var browserId = userSignature.BrowserId; // From payload

            // PDF Page 10: Include sessionId & browserId from cookies if set, fallback to payload
            var cookieSessionId = HttpContext.Request.Cookies["SessionId"];
            var cookieBrowserId = HttpContext.Request.Cookies["BrowserId"];
            if (!string.IsNullOrEmpty(cookieSessionId)) sessionId = cookieSessionId;
            if (!string.IsNullOrEmpty(cookieBrowserId)) browserId = cookieBrowserId;

            var url = $"{_configuration["JanParichay:ClientBaseUrl"]}/isTokenValid?" +
                      $"clientToken={clientToken!}" +
                      $"&sid={_configuration["JanParichay:ServiceId"]}" +
                      $"&sessionId={sessionId!}" +
                      $"&browserId={browserId!}";

            var response = await client.GetAsync(url);
            if (!response.IsSuccessStatusCode) return false;

            var json = await response.Content.ReadAsStringAsync();
            var result = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
            return result?["tokenValid"] == "true";
        }

        [HttpGet]
        public IActionResult GetPublicKey()
        {
            return Ok(new
            {
                publicKey = _rsaService.GetPublicKeyPem(),
                keyId = Guid.NewGuid().ToString("N")[..8]
            });
        }


        private static string GenerateOTP(int length)
        {
            var random = new Random();
            string otp = string.Empty;

            for (int i = 0; i < length; i++)
            {
                otp += random.Next(0, 10).ToString();
            }

            return otp;
        }
        private static bool IsStrongPassword(string password, IConfiguration config, out string? errorMessage)
        {
            errorMessage = null;

            if (string.IsNullOrEmpty(password))
            {
                errorMessage = "Password is required.";
                return false;
            }

            var policy = config.GetSection("PasswordPolicy");
            int minLen = policy.GetValue<int>("MinLength", 8);
            bool requireUpper = policy.GetValue<bool>("RequireUppercase", true);
            bool requireLower = policy.GetValue<bool>("RequireLowercase", true);
            bool requireDigit = policy.GetValue<bool>("RequireDigit", true);
            bool requireSpecial = policy.GetValue<bool>("RequireSpecialChar", true);

            // 1. Minimum length
            if (password.Length < minLen)
            {
                errorMessage = $"Password must be at least {minLen} characters.";
                return false;
            }

            // 2. Maximum length (prevent DoS)
            if (password.Length > 128)
            {
                errorMessage = "Password must not exceed 128 characters.";
                return false;
            }

            // 3. Uppercase
            if (requireUpper && !password.Any(char.IsUpper))
            {
                errorMessage = "Password must contain at least one uppercase letter.";
                return false;
            }

            // 4. Lowercase
            if (requireLower && !password.Any(char.IsLower))
            {
                errorMessage = "Password must contain at least one lowercase letter.";
                return false;
            }

            // 5. Digit
            if (requireDigit && !password.Any(char.IsDigit))
            {
                errorMessage = "Password must contain at least one digit.";
                return false;
            }

            // 6. Special character
            if (requireSpecial && !password.Any(ch => !char.IsLetterOrDigit(ch)))
            {
                errorMessage = "Password must contain at least one special character.";
                return false;
            }

            // 7. No whitespace
            if (password.Any(char.IsWhiteSpace))
            {
                errorMessage = "Password must not contain spaces.";
                return false;
            }

            // 8. Common/generic passwords
            var lower = password.ToLowerInvariant();
            var commonPasswords = new[] {
        "password", "123456", "admin", "user", "login", "welcome",
        "password123", "admin123", "user123", "login123", "welcome123",
        "admin@123", "qwerty", "abc123", "letmein", "monkey", "dragon"
    };
            if (commonPasswords.Any(common => lower.Contains(common)))
            {
                errorMessage = "This password is too common. Please choose a stronger password.";
                return false;
            }

            // 9. Repeated characters
            if (Regex.IsMatch(password, @"(\d)\1{2,}"))
            {
                errorMessage = "Password must not contain 3 or more repeated digits.";
                return false;
            }
            if (Regex.IsMatch(password, @"(.)\1{3,}"))
            {
                errorMessage = "Password must not contain 4 or more repeated characters.";
                return false;
            }

            // 10. Sequential characters
            const string sequences = "abcdefghijklmnopqrstuvwxyz0123456789qwertyuiopasdfghjklzxcvbnm";
            for (int i = 0; i <= lower.Length - 4; i++)
            {
                var substring = lower.Substring(i, 4);
                if (sequences.Contains(substring) || sequences.Contains(new string(substring.Reverse().ToArray())))
                {
                    errorMessage = "Password must not contain sequential characters (e.g., 'abcd', '1234', 'qwerty').";
                    return false;
                }
            }

            return true;
        }

        public IActionResult Index()
        {
            return View();
        }

        static string GetShortTitleFromRole(string role)
        {
            if (string.IsNullOrWhiteSpace(role))
                return "Unknown";

            var words = role.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return string.Concat(words.Select(w => char.ToUpper(w[0])));
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }

        [HttpGet]
        public async Task<IActionResult> GetApplicationByReference(string referencenumber)
        {
            if (string.IsNullOrWhiteSpace(referencenumber))
                return BadRequest(new { message = "Reference number is required." });

            var refNo = referencenumber.Trim();

            var app = await _dbContext.CitizenApplications
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Referencenumber == refNo);

            if (app == null)
                return NotFound(new { message = "Application not found for this reference number." });

            string? applicantName = null;
            string? dob = null;
            string? gender = null;
            string? mobile = null;
            string? applicantImageFile = null;

            // 1. Parse Formdetails JSON to find Applicant Details -> ApplicantImage File
            if (!string.IsNullOrWhiteSpace(app.Formdetails))
            {
                try
                {
                    var doc = JsonConvert.DeserializeObject<Dictionary<string, object>>(app.Formdetails);
                    if (doc != null && doc.TryGetValue("Applicant Details", out var applicantDetailsObj))
                    {
                        var applicantDetailsJson = applicantDetailsObj?.ToString();
                        if (!string.IsNullOrWhiteSpace(applicantDetailsJson))
                        {
                            var details = JsonConvert.DeserializeObject<List<Dictionary<string, object>>>(applicantDetailsJson);
                            if (details != null)
                            {
                                foreach (var item in details)
                                {
                                    var name = item.TryGetValue("name", out var n) ? n?.ToString() : null;
                                    var val = item.TryGetValue("value", out var v) ? v?.ToString() : null;
                                    var file = item.TryGetValue("File", out var f) ? f?.ToString() : null;

                                    switch (name)
                                    {
                                        case "ApplicantName":
                                            applicantName = val;
                                            break;
                                        case "DateOfBirth":
                                            dob = val;
                                            break;
                                        case "Gender":
                                            gender = val;
                                            break;
                                        case "MobileNumber":
                                            mobile = val;
                                            break;
                                        case "ApplicantImage":
                                            applicantImageFile = file ?? val;
                                            break;
                                    }
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore malformed Formdetails and try FormdetailsFlat below
                }
            }

            // 2. Fallback to FormdetailsFlat for text fields / image name
            if (!string.IsNullOrWhiteSpace(app.FormdetailsFlat))
            {
                try
                {
                    var flat = JsonConvert.DeserializeObject<Dictionary<string, object>>(app.FormdetailsFlat);
                    if (flat != null)
                    {
                        if (string.IsNullOrEmpty(applicantName) && flat.TryGetValue("ApplicantName", out var n))
                            applicantName = n?.ToString();
                        if (string.IsNullOrEmpty(dob) && flat.TryGetValue("DateOfBirth", out var d))
                            dob = d?.ToString();
                        if (string.IsNullOrEmpty(gender) && flat.TryGetValue("Gender", out var g))
                            gender = g?.ToString();
                        if (string.IsNullOrEmpty(mobile) && flat.TryGetValue("MobileNumber", out var m))
                            mobile = m?.ToString();
                        if (string.IsNullOrEmpty(applicantImageFile) && flat.TryGetValue("ApplicantImage", out var img))
                            applicantImageFile = img?.ToString();
                    }
                }
                catch
                {
                    // Ignore malformed FormdetailsFlat
                }
            }

            // 3. Fetch image bytes from Userdocuments
            string? imageBase64 = null;
            string? imageFileType = null;

            if (!string.IsNullOrWhiteSpace(applicantImageFile))
            {
                var fileName = Path.GetFileName(applicantImageFile.Trim());

                var docFile = await _dbContext.Userdocuments
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u =>
                        u.Filename == fileName ||
                        u.Filename.EndsWith("/" + fileName) ||
                        u.Filename.EndsWith("\\" + fileName));

                if (docFile?.Filedata != null && docFile.Filedata.Length > 0)
                {
                    imageFileType = string.IsNullOrWhiteSpace(docFile.Filetype)
                        ? "image/jpeg"
                        : docFile.Filetype;

                    imageBase64 = $"data:{imageFileType};base64,{Convert.ToBase64String(docFile.Filedata)}";
                }
            }

            return Ok(new
            {
                referencenumber = app.Referencenumber,
                referencenumberalphanumeric = app.Referencenumberalphanumeric,
                applicantName,
                dateOfBirth = dob,
                gender,
                mobileNumber = mobile,
                status = app.Status,
                latestWfDesignation = app.LatestWfDesignation,
                applicantImageFile,
                applicantImageBase64 = imageBase64
            });
        }


        [HttpPost("verify-face")]
        public async Task<IActionResult> VerifyFace([FromForm] VerifyFaceRequest request, [FromServices] FaceRecognition faceRecognition)
        {
            if (string.IsNullOrWhiteSpace(request.ReferenceNumber) || request.LiveImage == null)
                return BadRequest(new { message = "Reference number and live image are required." });

            // 1. Fetch the stored application
            var app = await _dbContext.CitizenApplications
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Referencenumber == request.ReferenceNumber);

            if (app == null)
                return NotFound(new { message = "Application not found." });

            // 2. Extract stored image filename (matching your existing parsing logic)
            string? storedFileName = null;

            // Try flat JSON first
            if (!string.IsNullOrWhiteSpace(app.FormdetailsFlat))
            {
                var flat = JsonConvert.DeserializeObject<Dictionary<string, object>>(app.FormdetailsFlat);
                if (flat?.TryGetValue("ApplicantImage", out var img) == true)
                    storedFileName = Path.GetFileName(img?.ToString()?.Trim());
            }

            // Fallback to nested JSON if flat is empty
            if (string.IsNullOrEmpty(storedFileName) && !string.IsNullOrWhiteSpace(app.Formdetails))
            {
                try
                {
                    var doc = JsonConvert.DeserializeObject<Dictionary<string, object>>(app.Formdetails);
                    if (doc != null && doc.TryGetValue("Applicant Details", out var applicantDetailsObj))
                    {
                        var details = JsonConvert.DeserializeObject<List<Dictionary<string, object>>>(applicantDetailsObj?.ToString()!);
                        if (details != null)
                        {
                            var imgItem = details.FirstOrDefault(i => i.TryGetValue("name", out var n) && n?.ToString() == "ApplicantImage");
                            if (imgItem != null && imgItem.TryGetValue("File", out var f))
                                storedFileName = Path.GetFileName(f?.ToString()?.Trim());
                        }
                    }
                }
                catch { /* Ignore malformed JSON */ }
            }

            // 3. Fetch the stored document bytes
            var storedDoc = await _dbContext.Userdocuments
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Filename.EndsWith(storedFileName ?? ""));

            if (storedDoc?.Filedata == null || storedDoc.Filedata.Length == 0)
                return BadRequest(new { message = "No stored photo found for this applicant." });

            // 4. Process Images for Face Recognition
            try
            {
                // FIX 1: Convert Stream to Bitmap first, then load into FaceRecognition
                using var liveStream = request.LiveImage.OpenReadStream();
                using var liveBitmap = new Bitmap(liveStream);
                using var liveImage = FaceRecognition.LoadImage(liveBitmap);

                // FIX 1: Convert byte[] to MemoryStream, then to Bitmap, then load
                using var storedStream = new MemoryStream(storedDoc.Filedata);
                using var storedBitmap = new Bitmap(storedStream);
                using var storedImage = FaceRecognition.LoadImage(storedBitmap);

                // Extract facial embeddings (128-dimensional vectors)
                var liveEncodings = faceRecognition.FaceEncodings(liveImage).FirstOrDefault();
                var storedEncodings = faceRecognition.FaceEncodings(storedImage).FirstOrDefault();

                if (liveEncodings == null || storedEncodings == null)
                    return BadRequest(new { message = "Face not clearly detected in one or both images. Please ensure good lighting and a clear, forward-facing photo." });

                // FIX 2: FaceDistance is a STATIC method. Call it on the class, not the instance.
                double distance = FaceRecognition.FaceDistance(storedEncodings, liveEncodings);

                // Standard dlib threshold for a "match" is <= 0.6 (lower distance = higher similarity)
                bool isMatch = distance <= 0.6;

                return Ok(new
                {
                    isMatch = isMatch,
                    similarityScore = Math.Round(distance, 4), // Rounded for cleaner frontend display
                    message = isMatch ? "Identity verified successfully." : "Face does not match the stored record."
                });
            }
            catch (Exception ex)
            {
                // Log the exception here in production: _logger.LogError(ex, "Face verification failed");
                return StatusCode(500, new { message = "Face verification failed due to an internal error.", error = ex.Message });
            }
        }

        // DTO for the request
        public class VerifyFaceRequest
        {
            public string ReferenceNumber { get; set; } = string.Empty;
            public IFormFile LiveImage { get; set; } = null!;
        }
    }
}
