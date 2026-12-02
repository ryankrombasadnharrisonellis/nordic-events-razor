using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.GuestHub;

[AllowAnonymous]
[AttendeeFormRecovery]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class IndexModel(AppDb db) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    public Event? Event { get; private set; }
    public string? Error { get; private set; }
    public List<Session> Sessions { get; private set; } = [];
    public Dictionary<string, AttendeeHubSession> Picks { get; private set; } = [];

    private async Task<Attendee?> ResolveAsync(string? code)
    {
        if (AttendeeHub.Hash(code) is not { } hash) return null;
        var now = DateTime.UtcNow;
        return await (from a in AttendeeHub.Eligible(db).AsNoTracking()
                      join ticket in db.Set<AttendeeHubAccess>().AsNoTracking() on a.Id equals ticket.AttendeeId
                      join e in db.Events.AsNoTracking() on a.EventId equals e.Id
                      where ticket.CodeHash == hash && ticket.ExpiresAt > now && e.Status != EventStatus.Cancelled
                      select a).FirstOrDefaultAsync();
    }

    private Task<Attendee?> CurrentAsync() => ResolveAsync(Request.Cookies[AttendeeHub.Cookie]);

    public async Task OnGetAsync(string? retry)
    {
        var attendee = await CurrentAsync();
        if (attendee is null)
        {
            Error = retry switch
            {
                "form" => "This form expired. Enter your access code again.",
                "cookie" => "Your code was accepted, but this browser did not keep your session. Open the hub in a regular browser tab with cookies enabled and try again.",
                "session" => "Your session ended. Enter your access code again.",
                _ => null
            };
            return;
        }
        Event = await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == attendee.EventId);
        if (Event is null) return;
        Sessions = await db.Sessions.AsNoTracking().Where(s => s.EventId == attendee.EventId && s.IsPublic)
            .Include(s => s.Speakers).ThenInclude(sp => sp.Speaker).OrderBy(s => s.StartsAt).ThenBy(s => s.Title).ToListAsync();
        Picks = await db.Set<AttendeeHubSession>().AsNoTracking().Where(s => s.AttendeeId == attendee.Id).ToDictionaryAsync(s => s.SessionId);
    }

    public async Task<IActionResult> OnPostEnterAsync(string? code)
    {
        if (code is { Length: <= 128 })
            code = string.Concat(code.Where(c => !char.IsWhiteSpace(c) && c != '-'));
        if (await ResolveAsync(code) is null)
        {
            Error = "This code is invalid or has expired. Ask the event team for a current code.";
            return Page();
        }
        Response.Cookies.Append(AttendeeHub.Cookie, code!, CookieSettings());
        return Redirect("/attendee?retry=cookie");
    }

    public IActionResult OnPostLeave()
    {
        Response.Cookies.Delete(AttendeeHub.Cookie, CookieSettings());
        return Redirect("/attendee");
    }

    private CookieOptions CookieSettings() => new()
    {
        HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/attendee"
    };

    public async Task<IActionResult> OnPostUpdateAsync(string sessionId, bool? save, int? rating)
    {
        if (!ModelState.IsValid || save.HasValue == rating.HasValue || rating is < 1 or > 5) return BadRequest();
        var attendee = await CurrentAsync();
        if (attendee is null) return Redirect("/attendee?retry=session");
        var now = DateTime.UtcNow;
        var allowed = await db.Sessions.AnyAsync(s => s.Id == sessionId && s.EventId == attendee.EventId
            && s.IsPublic && (!rating.HasValue || s.EndsAt <= now));
        if (!allowed) return NotFound();

        // Update one field at a time so a save and a rating sent from separate tabs can both succeed.
        if (save is { } saved)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO attendee_hub."AttendeeHubSession" ("attendeeId", "sessionId", saved)
                VALUES ({attendee.Id}, {sessionId}, {saved})
                ON CONFLICT ("attendeeId", "sessionId") DO UPDATE SET saved = EXCLUDED.saved
                """);
        else
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO attendee_hub."AttendeeHubSession" ("attendeeId", "sessionId", rating)
                VALUES ({attendee.Id}, {sessionId}, {rating})
                ON CONFLICT ("attendeeId", "sessionId") DO UPDATE SET rating = EXCLUDED.rating
                """);
        TempData["HubMessage"] = save.HasValue ? (save.Value ? "Added to your schedule." : "Removed from your schedule.") : "Your rating has been saved.";
        return Redirect(rating.HasValue ? "/attendee?view=feedback" : View == "saved" ? "/attendee?view=saved" : "/attendee#session-" + Uri.EscapeDataString(sessionId));
    }
}

// Razor validates the antiforgery token before calling a handler. Recover with a fresh GET form
// if an old tab submits a token from before a deployment or the browser drops the form cookie.
[AttributeUsage(AttributeTargets.Class)]
public sealed class AttendeeFormRecoveryAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is AntiforgeryValidationFailedResult)
            context.Result = new RedirectResult("/attendee?retry=form");
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
