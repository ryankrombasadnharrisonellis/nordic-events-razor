using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Pages.Events;

// All events as cards, laid out like the design team's Event Materials site (Ryan, 3 Dec):
// two big switches (Current / Previous), type pills with counts, then one card per event.
// Current = anything not closed or cancelled (soonest first); Previous = closed and cancelled (newest first).
public class IndexModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    public sealed record Tasks(int Done, int Total, int Overdue);

    public List<Event> Current { get; private set; } = [];
    public List<Event> Previous { get; private set; } = [];
    public List<Event> Rows { get; private set; } = [];
    public List<(EventType Type, int Count)> Types { get; private set; } = [];
    public Dictionary<string, int> StaffCounts { get; private set; } = [];
    public Dictionary<string, int> AttendeeCounts { get; private set; } = [];
    public Dictionary<string, int> KitCounts { get; private set; } = [];
    public Dictionary<string, Tasks> TaskCounts { get; private set; } = [];
    public Func<string, EventRights> Rights { get; private set; } = _ => Access.From(Role.Viewer, null);

    public static bool IsPrevious(Event e) => e.Status is EventStatus.Closed or EventStatus.Cancelled;

    public string Link(string? view = null, string? type = null) =>
        "?" + string.Join("&", new[]
        {
            $"view={view ?? View}",
            type is null ? null : $"type={type}",
            string.IsNullOrWhiteSpace(Q) ? null : $"q={Uri.EscapeDataString(Q)}",
        }.OfType<string>());

    public async Task OnGetAsync()
    {
        // Old links (?view=closed, ?view=upcoming, ?view=planning…) still land in the right half
        View = View?.ToLowerInvariant() is "previous" or "closed" or "cancelled" ? "previous" : "current";
        var all = await Db.Events.Include(e => e.Owner).Include(e => e.Venue).Include(e => e.Brands).ThenInclude(b => b.Brand)
            .OrderBy(e => e.StartDate).AsNoTracking().ToListAsync();
        var q = (Q ?? "").Trim();
        var found = all.Where(e => q.Length == 0 || $"{e.Name} {e.City} {e.Country} {e.Venue?.Name}".Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        Current = found.Where(e => !IsPrevious(e)).ToList();
        Previous = found.Where(IsPrevious).OrderByDescending(e => e.StartDate == Event.DatesTbcDay ? DateTime.MinValue : e.StartDate).ToList();

        var section = View == "previous" ? Previous : Current;
        Types = section.GroupBy(e => e.Type).Select(g => (g.Key, g.Count())).OrderBy(t => t.Key).ToList();
        if (!Enum.TryParse<EventType>(Type, true, out var type) || Types.All(t => t.Type != type)) Type = null;
        Rows = Type is null ? section : section.Where(e => e.Type == type).ToList();

        var ids = Rows.Select(e => e.Id).ToList();
        StaffCounts = await Db.EventStaff.Where(s => ids.Contains(s.EventId) && s.Status != AttendanceStatus.Declined)
            .GroupBy(s => s.EventId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        AttendeeCounts = await Db.Attendees.Where(a => ids.Contains(a.EventId) && a.Payment != PaymentStatus.Cancelled && a.Payment != PaymentStatus.RecordingsOnly)
            .GroupBy(a => a.EventId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        KitCounts = await Db.Kit.Where(k => ids.Contains(k.EventId) && k.Status != KitStatus.NotNeeded)
            .GroupBy(k => k.EventId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var today = TodayUtc;
        TaskCounts = await Db.Tasks.Where(t => ids.Contains(t.EventId)).GroupBy(t => t.EventId)
            .Select(g => new { g.Key, Done = g.Count(t => t.Status == TaskStatus.Done), Total = g.Count(), Overdue = g.Count(t => t.Status != TaskStatus.Done && t.DueDate < today) })
            .ToDictionaryAsync(x => x.Key, x => new Tasks(x.Done, x.Total, x.Overdue));
        Rights = await Access.MapAsync(Db, Me);
    }
}
