using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;

namespace NordicEvents.Web.Security;

// "View as" for demos: an admin switches to one of the example logins (the demo data's @nordic.demo accounts) to show
// what each level of access sees, then switches back. Only admins - or a session an admin switched - can switch,
// only to active example accounts, and never without the cookie that says who switched. Real accounts are never offered.
// Set NORDIC_EVENTS_EXAMPLE_ACCOUNTS=off to turn it off entirely.
public static class ExampleAccounts
{
    public const string SwitchedFromClaim = "switchedFrom";
    public const string SwitchedFromNameClaim = "switchedFromName";

    public sealed record Example(string Id, string Name, Role Role, string? JobTitle, string? AvatarColor, string What, List<string> Events);

    public static bool Enabled(IConfiguration config) => !string.Equals(config["NORDIC_EVENTS_EXAMPLE_ACCOUNTS"], "off", StringComparison.OrdinalIgnoreCase);

    public static bool IsExample(User u) => u.Active && u.Email.EndsWith("@nordic.demo", StringComparison.OrdinalIgnoreCase);

    public static string? SwitchedFrom(ClaimsPrincipal p) => p.FindFirstValue(SwitchedFromClaim);
    public static string? SwitchedFromName(ClaimsPrincipal p) => p.FindFirstValue(SwitchedFromNameClaim);

    // May this person see the example accounts menu? Admins, or anyone an admin switched to (so they can switch on or back)
    public static bool MaySwitch(ClaimsPrincipal p, IConfiguration config) => Enabled(config) && MayLogInAs(p);

    // Admins can log in as anyone (to see what they see and fix things for them); the session remembers the admin,
    // shows a "Back to …" bar, and every change made is logged as done by the admin. Not affected by the examples switch.
    public static bool MayLogInAs(ClaimsPrincipal p) => CurrentUser.From(p).Role == Role.Admin || SwitchedFrom(p) is not null;

    // What each role can do by default, in one line (custom access on an event is listed under it)
    public static string RoleSummary(Role role) => role switch
    {
        Role.Admin => "Everything on every event, plus the activity log",
        Role.EventManager => "Full access to every event: plan, change and choose who has access",
        Role.Staff => "Sees every event; changes their own tasks, own travel row, materials and walk-ins",
        Role.Finance => "Sees every event; changes the money: budgets, rates and payments",
        Role.Viewer => "Sees every event, changes nothing",
        _ => "",
    };

    public static async Task<List<Example>> ListAsync(AppDb db)
    {
        var users = (await db.Users.AsNoTracking().Where(u => u.Active && u.Email.ToLower().EndsWith("@nordic.demo")).ToListAsync())
            .OrderBy(u => u.Role).ThenBy(u => u.Name).ToList();
        var ids = users.Select(u => u.Id).ToList();
        var grants = await db.EventAccess.AsNoTracking().Where(a => ids.Contains(a.UserId))
            .Join(db.Events.AsNoTracking(), a => a.EventId, e => e.Id, (a, e) => new { Access = a, e.Name }).ToListAsync();
        var owned = await db.Events.AsNoTracking().Where(e => e.OwnerId != null && ids.Contains(e.OwnerId) && e.Status != EventStatus.Cancelled)
            .Select(e => new { e.OwnerId, e.Name }).ToListAsync();
        return users.Select(u =>
        {
            var events = grants.Where(g => g.Access.UserId == u.Id).OrderBy(g => g.Name).Select(g =>
                $"{g.Name}: {AccessPresets.Of(g.Access)?.Name ?? AccessPresets.Summary(Access.CleanAreas(g.Access.Areas))}").ToList();
            if (u.Role is not (Role.Admin or Role.EventManager))
                events.AddRange(owned.Where(o => o.OwnerId == u.Id).Select(o => $"{o.Name}: event owner (full access)"));
            return new Example(u.Id, u.Name, u.Role, u.JobTitle, u.AvatarColor, RoleSummary(u.Role), events);
        }).ToList();
    }

    public static Task SignInAsync(HttpContext http, User user, string? switchedFromId = null, string? switchedFromName = null) =>
        http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(user, switchedFromId, switchedFromName),
            new AuthenticationProperties { IsPersistent = true });

    // The login name: stays the same when the demo data is reloaded (ids change), so the session can find the person again
    public const string UsernameClaim = "username";

    public static ClaimsPrincipal Principal(User user, string? switchedFromId = null, string? switchedFromName = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(UsernameClaim, user.Username),
        };
        if (user.AvatarColor is not null) claims.Add(new("avatarColor", user.AvatarColor));
        if (switchedFromId is not null) { claims.Add(new(SwitchedFromClaim, switchedFromId)); claims.Add(new(SwitchedFromNameClaim, switchedFromName ?? "")); }
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }
}
