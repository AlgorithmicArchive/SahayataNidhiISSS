using System.Dynamic;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;
using JsonSerializer = System.Text.Json.JsonSerializer;
using System.Text.RegularExpressions;

public class UserHelperFunctions(IWebHostEnvironment webHostEnvironment, SwdjkContext dbcontext, ILogger<UserHelperFunctions> logger, IHttpClientFactory httpClientFactory, IConfiguration configuration)
{
    private readonly IWebHostEnvironment _webHostEnvironment = webHostEnvironment;
    private readonly SwdjkContext dbcontext = dbcontext;
    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
    private readonly IConfiguration _configuration = configuration;
    private readonly ILogger<UserHelperFunctions> _logger = logger;

    private HttpClient Client => _httpClientFactory.CreateClient();

    private string BaseUrl => _configuration["JanParichay:ClientBaseUrl"]!.TrimEnd('/');

    public async Task<string> GetFilePath(IFormFile? docFile = null, byte[]? fileData = null, string? fileName = null, string documentType = "document")
    {
        if ((docFile == null || docFile.Length == 0) && fileData == null)
        {
            return "No file provided.";
        }

        string uniqueName;
        byte[] data;
        string contentType;

        if (docFile != null)
        {
            // Handle IFormFile
            string fileExtension = Path.GetExtension(docFile.FileName);
            string shortGuid = Guid.NewGuid().ToString("N")[..12];
            uniqueName = shortGuid + fileExtension;
            contentType = docFile.ContentType;

            using var memoryStream = new MemoryStream();
            await docFile.CopyToAsync(memoryStream);
            data = memoryStream.ToArray();
        }
        else
        {
            // Handle programmatically generated file
            if (fileData == null)
            {
                throw new ArgumentNullException(nameof(fileData));
            }

            // Determine file type from fileData (check for PDF signature)
            string fileExtension;
            if (fileData.Length > 5 && fileData[0] == 0x25 && fileData[1] == 0x50 && fileData[2] == 0x44 && fileData[3] == 0x46 && fileData[4] == 0x2D)
            {
                // Confirmed PDF (%PDF- signature)
                fileExtension = ".pdf";
                contentType = "application/pdf";
            }
            else
            {
                throw new NotSupportedException("Unsupported file type. Only PDF is supported.");
            }

            string shortGuid = Guid.NewGuid().ToString("N")[..12];
            uniqueName = shortGuid + fileExtension;
            data = fileData;
        }

        if (fileName != null)
        {
            var existingFile = dbcontext.Userdocuments.FirstOrDefault(f => f.Filename == fileName);
            if (existingFile != null)
            {
                dbcontext.Userdocuments.Remove(existingFile);
                await dbcontext.SaveChangesAsync();
            }
        }

        // Save to database to generate FileId
        var fileModel = new Userdocuments
        {
            Filename = fileName ?? uniqueName,
            Filetype = contentType,
            Filesize = data.Length,
            Filedata = data,
            Documenttype = documentType,
            Updatedat = DateTime.Now
        };

        dbcontext.Userdocuments.Add(fileModel);
        await dbcontext.SaveChangesAsync();

        return uniqueName;
    }

    public string GetCurrentFinancialYear()
    {
        var today = DateTime.Today;
        int startYear = today.Month < 4 ? today.Year - 1 : today.Year;
        int endYear = startYear + 1;

        // Format: yyyy-yy (e.g., 2025-26)
        return $"{startYear}-{endYear % 100:00}";
    }

    // Removed UpdateApplication function as requested

    public string[] GenerateUniqueRandomCodes(int numberOfCodes, int codeLength)
    {
        HashSet<string> codesSet = new HashSet<string>();
        Random random = new();

        while (codesSet.Count < numberOfCodes)
        {
            const string chars = "0123456789";
            char[] codeChars = new char[codeLength];

            for (int i = 0; i < codeLength; i++)
            {
                codeChars[i] = chars[random.Next(chars.Length)];
            }

            string newCode = new(codeChars);
            codesSet.Add(newCode.ToString());
        }

        string[] codesArray = new string[numberOfCodes];
        codesSet.CopyTo(codesArray);
        return codesArray;
    }

    public void InsertHistory(string referenceNumber, string ActionTaken, string ActionTaker, string Remarks, string LocationLevel, int LocationValue)
    {
        var history = new Actionhistory
        {
            Referencenumber = referenceNumber,
            Actiontaken = ActionTaken,
            Actiontaker = ActionTaker,
            Remarks = Remarks,
            Locationlevel = LocationLevel,
            Locationvalue = LocationValue,
            Actiontakendate = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture)
        };
        dbcontext.Actionhistory.Add(history);
        dbcontext.SaveChanges();
    }

    public bool DeleteFile(string filePath)
    {
        try
        {
            if (string.IsNullOrEmpty(filePath))
            {
                return false;
            }

            var fullPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", filePath.TrimStart('/'));

            if (System.IO.File.Exists(fullPath))
            {
                System.IO.File.Delete(fullPath);
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error deleting file: {ex.Message}");
            return false;
        }
    }

    // ENCRYPT
    public async Task<string> EncryptStringAsync(string plainText)
    {
        var url = $"{BaseUrl}/encryption";

        var requestBody = new
        {
            AESString = plainText
        };

        var content = new StringContent(
            JsonSerializer.Serialize(requestBody),
            Encoding.UTF8,
            "application/json"
        );

        _logger.LogInformation("Encrypt Request: {Body}", JsonSerializer.Serialize(requestBody));

        var response = await Client.PostAsync(url, content);
        var responseContent = await response.Content.ReadAsStringAsync();

        _logger.LogInformation("Encrypt Response: {Content}", responseContent);

        response.EnsureSuccessStatusCode();

        var result = JsonSerializer.Deserialize<EncryptResponse>(responseContent,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new Exception("Encrypt failed: null response");

        if (!string.Equals(result.Status, "success", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(result.Data?.Signature))
        {
            throw new Exception($"Encrypt failed: {responseContent}");
        }

        return result.Data.Signature;
    }

    public async Task<UserSignature> DecryptStringAsync(string encryptedText)
    {
        var url = $"{BaseUrl}/decryption";

        var jsonBody = JsonSerializer.Serialize(new
        {
            EncryptedString = encryptedText
        });

        var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        var response = await Client.PostAsync(url, content);
        var responseString = await response.Content.ReadAsStringAsync();

        _logger.LogInformation("Decrypt Response: {Content}", responseString);

        response.EnsureSuccessStatusCode();

        var result = JsonSerializer.Deserialize<DecryptResponse>(responseString,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new Exception("Decrypt failed: null response");

        if (result.Status?.ToLower() != "success" || result.Data?.Signature == null)
            throw new Exception($"Decrypt failed: {responseString}");

        return result.Data.Signature;
    }

    // HMAC
    public async Task<string> GetHmacSignatureAsync(string input)
    {
        var url = $"{BaseUrl}/hmac";

        var requestBody = new
        {
            HmacString = input
        };

        var content = new StringContent(
            JsonSerializer.Serialize(requestBody),
            Encoding.UTF8,
            "application/json"
        );

        _logger.LogInformation("HMAC Request: {Body}", JsonSerializer.Serialize(requestBody));

        var response = await Client.PostAsync(url, content);
        var responseContent = await response.Content.ReadAsStringAsync();

        _logger.LogInformation("HMAC Response: {Content}", responseContent);

        response.EnsureSuccessStatusCode();

        var result = JsonSerializer.Deserialize<HmacResponse>(
            responseContent,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new Exception("HMAC failed: null response");

        if (!string.Equals(result.Status, "success", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(result.Data?.Signature))
        {
            throw new Exception($"HMAC failed: {responseContent}");
        }

        return result.Data.Signature;
    }


    public async Task<Users> FindOrCreateJanParichayUser(UserSignature userSignature)
    {
        if (userSignature == null)
            throw new ArgumentException("Invalid JanParichay user data");

        var jpUserId = userSignature.UserId?.Trim();
        var jpUserName = userSignature.UserName?.Trim();
        var jpLoginId = userSignature.LoginId?.Trim();
        var jpEmail = userSignature.Email?.Trim();
        var jpMobile = userSignature.MobileNo?.Trim();
        var jpFullName = userSignature.FullName?.Trim();
        var cscId = userSignature.CscId?.Trim();
        var issuer = userSignature.Issuer;

        if (string.IsNullOrEmpty(jpUserId))
            throw new ArgumentException("Invalid JanParichay user data: Missing UserId");

        string? actualEmail =
            !string.IsNullOrWhiteSpace(jpEmail) && jpEmail.Contains('@') ? jpEmail : null;

        string? actualMobile =
            !string.IsNullOrWhiteSpace(jpMobile) ? jpMobile : null;

        string? preferredUsername =
            !string.IsNullOrWhiteSpace(jpUserName) ? jpUserName
          : !string.IsNullOrWhiteSpace(jpLoginId) ? jpLoginId
          : !string.IsNullOrWhiteSpace(cscId) ? cscId
          : null;

        if (string.IsNullOrEmpty(preferredUsername))
            throw new ArgumentException(
                "Invalid JanParichay user data: Missing UserName/LoginId/CscId");

        bool isCscKiosOperator =
            !string.IsNullOrWhiteSpace(cscId)
            && long.TryParse(cscId, out _)
            && string.Equals(issuer, "CSC", StringComparison.OrdinalIgnoreCase);

        // CSC login kill-switch. Missing or unparseable => ENABLED.
        var cscLoginEnabledRaw = _configuration["CscLogin:Enabled"];
        bool cscLoginEnabled =
            !bool.TryParse(cscLoginEnabledRaw, out var parsedCscLoginEnabled) || parsedCscLoginEnabled;

        if (!cscLoginEnabled && string.Equals(issuer, "CSC", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "CSC SSO blocked by config. Issuer={Issuer}, UserId={UserId}, CscLogin:Enabled={Enabled}",
                issuer, jpUserId, cscLoginEnabledRaw);
            return null!;   // caller (SSOCallback) redirects to /csc-login
        }

        // ── LOOKUP ──────────────────────────────────────────────────────────
        Users? existingUser = null;

        // 1. Email
        if (actualEmail != null)
        {
            var emailLower = actualEmail.ToLower();
            existingUser = await dbcontext.Users
                .FirstOrDefaultAsync(u => u.Email != null && u.Email.ToLower() == emailLower);
        }

        // 2. JanParichay UserId saved in Username/Email by old code
        if (existingUser == null)
        {
            var jpUserIdLower = jpUserId.ToLower();
            existingUser = await dbcontext.Users
                .FirstOrDefaultAsync(u => (u.Username != null && u.Username.ToLower() == jpUserIdLower) ||
                                          (u.Email != null && u.Email.ToLower() == jpUserIdLower));
        }

        // 3. Username
        if (existingUser == null)
        {
            var prefUserLower = preferredUsername.ToLower();
            existingUser = await dbcontext.Users
                .FirstOrDefaultAsync(u => u.Username != null && u.Username.ToLower() == prefUserLower);
        }

        // 4. Mobile: link only if there is one match AND the name agrees
        if (existingUser == null && actualMobile != null)
        {
            var matches = await dbcontext.Users
                .Where(u => u.Mobilenumber == actualMobile)
                .Take(2)
                .ToListAsync();

            // The mobile number identifies the account. The name is NOT compared: JanParichay lets
            // a user change their name, and a designation's number can pass to a new holder
            // (e.g. a different DSWO), so the name is simply synced below.
            if (matches.Count == 1)
            {
                existingUser = matches[0];
            }
            else if (matches.Count > 1)
            {
                // Several accounts share this number: cannot tell which one is meant.
                _logger.LogWarning("Mobile {Mobile} matches multiple users; cannot link UserId {UserId}", actualMobile, jpUserId);
                return null!;
            }
        }

        // ── UPDATE ──────────────────────────────────────────────────────────
        if (existingUser != null)
        {
            _logger.LogInformation("Matched user {Id} for UserId {UserId}", existingUser.Userid, jpUserId);

            bool updated = false;
            var originalUsertype = existingUser.Usertype;

            // Kios Operator upgrade
            if (isCscKiosOperator &&
                !string.Equals(existingUser.Usertype, "Kios Operator", StringComparison.OrdinalIgnoreCase))
            {
                existingUser.Usertype = "Kios Operator";
                updated = true;
                _logger.LogInformation("User {Id} upgraded to Kios Operator.", existingUser.Userid);
            }

            // csc_id in Additionaldetails
            if (isCscKiosOperator)
            {
                try
                {
                    var dict = string.IsNullOrWhiteSpace(existingUser.Additionaldetails)
                        ? new Dictionary<string, object>()
                        : JsonConvert.DeserializeObject<Dictionary<string, object>>(existingUser.Additionaldetails)
                          ?? new Dictionary<string, object>();

                    if (!dict.TryGetValue("csc_id", out var prev) || prev?.ToString() != cscId)
                    {
                        dict["csc_id"] = cscId!;
                        existingUser.Additionaldetails = JsonConvert.SerializeObject(dict);
                        updated = true;
                    }
                }
                catch (Newtonsoft.Json.JsonException ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to parse Additionaldetails for user {Id}, overwriting with CSC ID",
                        existingUser.Userid);
                    existingUser.Additionaldetails = JsonConvert.SerializeObject(new { csc_id = cscId });
                    updated = true;
                }
            }

            // Name
            if (!string.IsNullOrEmpty(jpFullName) && existingUser.Name != jpFullName)
            {
                existingUser.Name = jpFullName;
                updated = true;
            }

            // Username (protected JK officers are skipped)
            bool isProtectedOfficerUsername =
                string.Equals(originalUsertype, "Officer", StringComparison.OrdinalIgnoreCase)
                && existingUser.Username != null
                && existingUser.Username.StartsWith("JK", StringComparison.OrdinalIgnoreCase);

            if (!isProtectedOfficerUsername && existingUser.Username != preferredUsername)
            {
                var desiredLower = preferredUsername.ToLower();
                var usernameTaken = await dbcontext.Users.AnyAsync(u =>
                    u.Userid != existingUser.Userid &&
                    u.Username != null &&
                    u.Username.ToLower() == desiredLower);

                if (!usernameTaken)
                {
                    existingUser.Username = preferredUsername;
                    updated = true;
                }
                else
                {
                    _logger.LogWarning("Username already taken; not synced for user {Id}", existingUser.Userid);
                }
            }

            // Email
            if (actualEmail != null && existingUser.Email != actualEmail)
            {
                var emailLower = actualEmail.ToLower();
                var emailTaken = await dbcontext.Users.AnyAsync(u =>
                    u.Userid != existingUser.Userid &&
                    u.Email != null &&
                    u.Email.ToLower() == emailLower);

                if (!emailTaken)
                {
                    existingUser.Email = actualEmail;
                    updated = true;
                }
                else
                {
                    _logger.LogWarning("Email already taken; not synced for user {Id}", existingUser.Userid);
                }
            }

            // Email validity: the stored email is the one JanParichay sent
            if (actualEmail != null
                && existingUser.Isemailvalid != true
                && string.Equals(existingUser.Email, actualEmail, StringComparison.OrdinalIgnoreCase))
            {
                existingUser.Isemailvalid = true;
                updated = true;
            }

            // Mobile
            if (actualMobile != null && existingUser.Mobilenumber != actualMobile)
            {
                existingUser.Mobilenumber = actualMobile;
                updated = true;
            }

            if (updated)
            {
                try
                {
                    await dbcontext.SaveChangesAsync();
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogError(ex, "Failed to update user {Id}", existingUser.Userid);
                    return null!;
                }
            }

            // No Isemailvalid gate: a successful JanParichay login is enough
            return existingUser;
        }

        // ── CREATE ──────────────────────────────────────────────────────────
        var additionalDetailsDict = new Dictionary<string, object?>
        {
            { "DateOfBirth", userSignature.Dob }
        };
        if (isCscKiosOperator)
            additionalDetailsDict["csc_id"] = cscId;

        var newUser = new Users
        {
            Name = $"{userSignature.FirstName?.ToUpper()} {userSignature.LastName?.ToUpper()}".Trim(),
            Username = preferredUsername,
            Email = actualEmail,
            Mobilenumber = actualMobile,
            Usertype = isCscKiosOperator ? "Kios Operator" : (userSignature.UserType ?? "Citizen"),
            Profile = string.IsNullOrWhiteSpace(userSignature.ProfilePic)
                ? "/assets/images/profile.jpg"
                : userSignature.ProfilePic,
            Backupcodes = null,
            Additionaldetails = JsonConvert.SerializeObject(additionalDetailsDict),
            Isemailvalid = actualEmail != null,
            Registereddate = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt")
        };

        dbcontext.Users.Add(newUser);

        try
        {
            await dbcontext.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Failed to create user for UserId {UserId}", jpUserId);
            return null!;
        }

        return newUser;
    }

    public string GetJanParichayLogoutUrl(
        string clientToken,
        string sessionId,
        string browserId,
        string sid,
        string userAgent,
        string tid)
    {
        var baseUrl = _configuration["JanParichay:JanParichayBaseUrl"]!.TrimEnd('/');

        var signatureBase = $"JanParichay{tid}{baseUrl}/v1/salt/api/client/logout{clientToken}{sid}{sessionId}";

        var clientSignature = GetHmacSignatureAsync(signatureBase).GetAwaiter().GetResult();

        var url = $"{baseUrl}/v1/salt/api/client/logout?" +
                  $"clientToken={clientToken}" +
                  $"&sid={sid}" +
                  $"&sessionId={sessionId}" +
                  $"&browserId={browserId}" +
                  $"&ua={userAgent}" +
                  $"&tid={tid}" +
                  $"&cs={clientSignature}";

        _logger.LogInformation("JanParichay Logout Redirect URL: {Url}", url);
        return url;
    }

    public string GetDepartment(Users user)
    {
        if (user.Usertype != "Admin") return "";
        try
        {
            var details = JsonConvert.DeserializeObject<Dictionary<string, object>>(user.Additionaldetails!);
            if (details?.TryGetValue("Department", out var deptId) == true)
            {
                int id = Convert.ToInt32(deptId);
                return dbcontext.Departments.FirstOrDefault(d => d.Departmentid == id)?.Departmentname ?? "";
            }
        }
        catch { }
        return "";
    }

    public string GenerateJwt(Users user, string clientToken, Guid sessionId)
    {
        var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, user.Userid.ToString()),
        new(ClaimTypes.Name, user.Username!),
        new(ClaimTypes.Role, user.Usertype!),
        new("Profile", user.Profile!),
        new("JanParichayClientToken", clientToken),
        new("SessionId", sessionId.ToString()), // Use passed sessionId
    };

        var key = Encoding.ASCII.GetBytes(_configuration["JWT:Secret"]!);
        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.Now.AddHours(12),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature),
            Issuer = _configuration["JWT:Issuer"],
            Audience = _configuration["JWT:Audience"]
        };

        var tokenHandler = new JwtSecurityTokenHandler();
        var token = tokenHandler.CreateToken(tokenDescriptor);
        return tokenHandler.WriteToken(token);
    }
}
