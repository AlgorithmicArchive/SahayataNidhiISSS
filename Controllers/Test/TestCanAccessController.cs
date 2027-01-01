using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>
    /// Lets the frontend ask "may I see the test pages?" before it renders them.
    /// Open to any logged-in user (it must answer false for everybody who is not allowed), so it is
    /// deliberately NOT behind [TestSandbox]. It only ever returns a yes/no for the caller's own account.
    /// </summary>
    [Authorize]
    [Route("Sandbox/[action]")]
    public class TestCanAccessController : Controller
    {
        [HttpGet]
        public async Task<IActionResult> CanAccess()
        {
            bool allowed = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int userId)
                           && await TestSandboxAttribute.IsTestUserAsync(HttpContext.RequestServices, userId);
            return Json(new { allowed });
        }
    }
}
