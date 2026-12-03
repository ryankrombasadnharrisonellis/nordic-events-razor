using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Security;

// Checked on every request with a login cookie, so a change an admin makes to someone's login applies at once:
// a new login type (role) or name takes effect on their next click, a removed login is signed out, and a
// "logged in as" session ends if the admin who started it is no longer an active admin. Reloading the demo data
// (new ids for everyone) keeps people signed in: the same login is found again by its username.
public static class SessionCheck
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var p = ctx.Principal;
        var id = p?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (p is null || string.IsNullOrEmpty(id)) return;
        var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDb>();
        // A demo data reload gives everyone new ids: find the same login by its username (older sessions: by name)
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id)
            ?? await SamePersonAsync(db, p.FindFirstValue(ExampleAccounts.UsernameClaim), p.FindFirstValue(ClaimTypes.Name), null);
        var fromId = ExampleAccounts.SwitchedFrom(p);
        var fromName = ExampleAccounts.SwitchedFromName(p);
        if (fromId is not null && !await db.Users.AnyAsync(u => u.Id == fromId && u.Active && u.Role == Role.Admin))
            fromId = (await SamePersonAsync(db, null, fromName, Role.Admin))?.Id;
        if (user is null || !user.Active || (ExampleAccounts.SwitchedFrom(p) is not null && fromId is null))
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        if (user.Id == id && fromId == ExampleAccounts.SwitchedFrom(p) && p.FindFirstValue(ClaimTypes.Role) == user.Role.ToString()
            && p.FindFirstValue(ClaimTypes.Name) == user.Name && p.FindFirstValue("avatarColor") == user.AvatarColor
            && p.FindFirstValue(ExampleAccounts.UsernameClaim) == user.Username) return;
        ctx.ReplacePrincipal(ExampleAccounts.Principal(user, fromId, fromName));
        ctx.ShouldRenew = true;
    }

    // One active login with this username, or (when there is no username) the only active login with this name
    private static async Task<User?> SamePersonAsync(AppDb db, string? username, string? name, Role? role)
    {
        if (!string.IsNullOrEmpty(username))
            return await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Active && u.Username == username && (role == null || u.Role == role));
        if (string.IsNullOrEmpty(name)) return null;
        var same = await db.Users.AsNoTracking().Where(u => u.Active && u.Name == name && (role == null || u.Role == role)).Take(2).ToListAsync();
        return same.Count == 1 ? same[0] : null;
    }
}
