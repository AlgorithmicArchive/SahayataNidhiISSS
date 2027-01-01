using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Controllers.Test;
using SahayataNidhi.Models.Entities;

namespace SahayataNidhi.Controllers.Admin
{
    /// <summary>
    /// Admin: decides who may use the test section (the /Sandbox/... sandbox endpoints).
    /// Access = users.additionaldetails contains "IsTestUser": true (see TestSandboxAttribute).
    /// Nobody has it by default; the column is only touched when an admin grants or revokes access
    /// for one specific user. Revoking removes the key again (and restores NULL when it held nothing else).
    /// </summary>
    public partial class AdminController
    {
        private const int TestAccessMinSearchLength = 3;
        private const int TestAccessMaxResults = 25;

        private static object ToTestAccessRow(Users u) => new
        {
            userId = u.Userid,
            username = u.Username,
            name = u.Name,
            email = u.Email,
            mobileNumber = u.Mobilenumber,
            userType = u.Usertype,
            isTestUser = HasTestAccess(u.Additionaldetails)
        };

        private static bool HasTestAccess(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try { return JObject.Parse(json).Value<bool?>("IsTestUser") == true; }
            catch { return false; }
        }

        /// <summary>Search by username, email or mobile number (contains, case-insensitive).</summary>
        [Route("api/searchusers")]
        [HttpGet]
        public async Task<IActionResult> SearchSandboxUsers(string? q)
        {
            q = q?.Trim();
            if (string.IsNullOrEmpty(q) || q.Length < TestAccessMinSearchLength)
                return Json(new { status = false, message = $"Type at least {TestAccessMinSearchLength} characters of a username, email or mobile number." });

            // Escape LIKE wildcards so the term is matched literally.
            string pattern = "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

            var users = await dbcontext.Users.AsNoTracking()
                .Where(u => EF.Functions.ILike(u.Username!, pattern)
                         || EF.Functions.ILike(u.Email!, pattern)
                         || EF.Functions.ILike(u.Mobilenumber!, pattern))
                .OrderBy(u => u.Username)
                .Take(TestAccessMaxResults + 1)
                .ToListAsync();

            return Json(new
            {
                status = true,
                truncated = users.Count > TestAccessMaxResults,
                users = users.Take(TestAccessMaxResults).Select(ToTestAccessRow)
            });
        }

        /// <summary>Everyone who currently has test access.</summary>
        [Route("api/allowedusers")]
        [HttpGet]
        public async Task<IActionResult> GetSandboxUsers()
        {
            // The JSON is passed as a parameter: FromSqlRaw would treat a literal {...} as a format placeholder.
            var users = await dbcontext.Users.FromSqlRaw(
                    "SELECT * FROM users WHERE additionaldetails @> {0}::jsonb",
                    "{\"IsTestUser\": true}")
                .AsNoTracking()
                .OrderBy(u => u.Username)
                .ToListAsync();

            return Json(new { status = true, users = users.Select(ToTestAccessRow) });
        }

        public class SetTestAccessRequest
        {
            public int UserId { get; set; }
            public bool Allow { get; set; }
        }

        /// <summary>Grants or revokes test-section access for one user.</summary>
        [Route("api/updateaccess")]
        [HttpPost]
        public async Task<IActionResult> SetSandboxAccess([FromBody] SetTestAccessRequest request)
        {
            var user = await dbcontext.Users.FirstOrDefaultAsync(u => u.Userid == request.UserId);
            if (user == null) return Json(new { status = false, message = "User not found." });

            JObject details;
            try
            {
                details = string.IsNullOrWhiteSpace(user.Additionaldetails)
                    ? new JObject()
                    : JObject.Parse(user.Additionaldetails);
            }
            catch
            {
                return Json(new { status = false, message = "This user's additional details are not valid JSON; not changed." });
            }

            if (request.Allow)
            {
                details["IsTestUser"] = true;
                user.Additionaldetails = details.ToString(Newtonsoft.Json.Formatting.None);
            }
            else
            {
                // Only touch the column when the flag is actually there.
                if (!details.Remove("IsTestUser"))
                    return Json(new { status = true, message = "User already has no test access.", user = ToTestAccessRow(user) });

                user.Additionaldetails = details.Count == 0 ? null : details.ToString(Newtonsoft.Json.Formatting.None);
            }

            await dbcontext.SaveChangesAsync();
            HttpContext.RequestServices.GetRequiredService<IMemoryCache>()
                .Remove(TestSandboxAttribute.CacheKey(user.Userid));

            return Json(new
            {
                status = true,
                message = request.Allow
                    ? $"{user.Username} can now use the test section."
                    : $"{user.Username} can no longer use the test section.",
                user = ToTestAccessRow(user)
            });
        }
    }
}
