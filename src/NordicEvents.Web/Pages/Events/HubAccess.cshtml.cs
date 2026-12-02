using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Events;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class HubAccessModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public Event Event { get; private set; } = null!;
    public List<Attendee> Rows { get; private set; } = [];
    public Dictionary<string, DateTime> Expires { get; private set; } = [];
    public string? IssuedCode { get; private set; }
    public string? Recipient { get; private set; }

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == Id);
        if (e is null) return NotFound();
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!Access.CanEdit(Me.Role) || !rights.Edits("attendees")) return StatusCode(403);
        Event = e;
        var people = AttendeeHub.Eligible(Db).AsNoTracking().Where(a => a.EventId == Id);
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var term = Q.Trim().ToLowerInvariant();
            people = people.Where(a => (a.FirstName + " " + a.LastName).ToLower().Contains(term));
        }
        Rows = await people.OrderBy(a => a.LastName).ThenBy(a => a.FirstName).Take(100).ToListAsync();
        var ids = Rows.Select(a => a.Id).ToArray();
        Expires = await Db.Set<AttendeeHubAccess>().AsNoTracking().Where(a => ids.Contains(a.AttendeeId))
            .ToDictionaryAsync(a => a.AttendeeId, a => a.ExpiresAt);
        return null;
    }

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ?? Page();

    public async Task<IActionResult> OnPostAccessAsync(string attendeeId, bool revoke)
    {
        if (await LoadAsync() is { } stop) return stop;
        if (!revoke && Event.Status == EventStatus.Cancelled) return BadRequest();
        var people = revoke ? Db.Attendees.AsQueryable() : AttendeeHub.Eligible(Db);
        var attendee = await people.AsNoTracking().FirstOrDefaultAsync(a => a.EventId == Id && a.Id == attendeeId);
        if (attendee is null) return NotFound();
        Recipient = $"{attendee.FirstName} {attendee.LastName}";
        await using var tx = await Db.Database.BeginTransactionAsync();
        int changed;
        if (revoke)
        {
            changed = await Db.Set<AttendeeHubAccess>().Where(a => a.AttendeeId == attendeeId).ExecuteDeleteAsync();
            Expires.Remove(attendeeId);
        }
        else
        {
            IssuedCode = AttendeeHub.NewCode();
            var expires = DateTime.UtcNow.AddDays(14);
            changed = await Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO attendee_hub."AttendeeHubAccess" ("attendeeId", "codeHash", "expiresAt")
                VALUES ({attendeeId}, {AttendeeHub.Hash(IssuedCode)}, {expires} AT TIME ZONE 'UTC')
                ON CONFLICT ("attendeeId") DO UPDATE SET "codeHash" = EXCLUDED."codeHash", "expiresAt" = EXCLUDED."expiresAt"
                """);
            Expires[attendeeId] = expires;
        }
        if (changed > 0)
        {
            Db.Activities.Add(new() { EventId = Id, UserId = Me.Id, Action = revoke ? "revoked" : "issued",
                Entity = "AttendeeHubAccess", EntityId = attendeeId, Summary = $"{(revoke ? "Revoked" : "Issued")} attendee hub access for {Recipient}" });
            await Db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        if (!revoke) return Page();
        Flash("Attendee access revoked.");
        return RedirectToPage(new { Id, Q });
    }
}
