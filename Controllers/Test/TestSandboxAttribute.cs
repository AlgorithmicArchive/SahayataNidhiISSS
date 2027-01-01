using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json.Linq;
using SahayataNidhi.Models.Entities;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>
    /// Gate for every /Sandbox/... endpoint.
    ///
    /// A user may use the sandbox only when users.additionaldetails contains  "IsTestUser": true.
    /// Everyone else (including every real citizen) gets 404, so the endpoints look like they don't exist.
    /// Flip the flag in the database and it takes effect within a minute, no restart:
    ///   UPDATE users SET additionaldetails = COALESCE(additionaldetails,'{}'::jsonb) || '{"IsTestUser": true}' WHERE username = '…';
    ///   UPDATE users SET additionaldetails = additionaldetails - 'IsTestUser'                                  WHERE username = '…';
    ///
    /// Master switch (appsettings):  "TestSandbox": { "Enabled": false }  → all test endpoints 404 for everybody.
    /// Endpoints marked [AllowAnonymous] (the PDF viewer's DisplayFile) cannot be tied to a user, so only the
    /// master switch applies to them.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public class TestSandboxAttribute : Attribute, IAsyncAuthorizationFilter
    {
        private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);

        /// <summary>Cache key of a user's "is test user" answer; the admin screen evicts it on every change.</summary>
        internal static string CacheKey(int userId) => $"test_sandbox_user_{userId}";

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            var services = context.HttpContext.RequestServices;
            var config = services.GetRequiredService<IConfiguration>();

            if (config.GetValue("TestSandbox:Enabled", true) == false)
            {
                context.Result = new NotFoundResult();
                return;
            }

            if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any()) return;

            if (!int.TryParse(context.HttpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int userId))
            {
                context.Result = new NotFoundResult();
                return;
            }

            if (!await IsTestUserAsync(services, userId))
                context.Result = new NotFoundResult();
        }
        /// <summary>
        /// True when the sandbox is enabled and this user has "IsTestUser": true. Cached for a minute;
        /// the admin screen evicts the entry on every change. Also used by /Sandbox/CanAccess so the
        /// frontend can hide the test pages from everyone else.
        /// </summary>
        internal static async Task<bool> IsTestUserAsync(IServiceProvider services, int userId)
        {
            if (services.GetRequiredService<IConfiguration>().GetValue("TestSandbox:Enabled", true) == false)
                return false;

            var cache = services.GetRequiredService<IMemoryCache>();
            string key = CacheKey(userId);

            if (!cache.TryGetValue(key, out bool isTestUser))
            {
                var db = services.GetRequiredService<SwdjkContext>();
                string? json = await db.Users.AsNoTracking()
                    .Where(u => u.Userid == userId)
                    .Select(u => u.Additionaldetails)
                    .FirstOrDefaultAsync();

                isTestUser = false;
                if (!string.IsNullOrWhiteSpace(json))
                {
                    try { isTestUser = JObject.Parse(json).Value<bool?>("IsTestUser") == true; }
                    catch { /* malformed JSON → not a test user */ }
                }
                cache.Set(key, isTestUser, CacheFor);
            }

            return isTestUser;
        }
    }
}
