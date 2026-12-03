using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Security;

// Checked on every request with a login cookie, so a change an admin makes to someone's login applies at once:
// a new login type (role) or name takes effect on their next click, a removed login is signed out, and a
// "logged in as" session ends if the admin who started it is no longer an active admin.
public static class SessionCheck
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var p = ctx.Principal;
        var id = p?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (p is null || string.IsNullOrEmpty(id)) return;
        var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDb>();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
        var fromId = ExampleAccounts.SwitchedFrom(p);
        var adminStillThere = fromId is null || await db.Users.AnyAsync(u => u.Id == fromId && u.Active && u.Role == Role.Admin);
        if (user is null || !user.Active || !adminStillThere)
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        if (p.FindFirstValue(ClaimTypes.Role) == user.Role.ToString() && p.FindFirstValue(ClaimTypes.Name) == user.Name
            && p.FindFirstValue("avatarColor") == user.AvatarColor) return;
        ctx.ReplacePrincipal(ExampleAccounts.Principal(user, fromId, ExampleAccounts.SwitchedFromName(p)));
        ctx.ShouldRenew = true;
    }
}
