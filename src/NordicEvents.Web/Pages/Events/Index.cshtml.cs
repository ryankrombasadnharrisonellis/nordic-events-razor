using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Events;

// All events, searchable, with the same filters and counts as the Node app's Events page.
// "Upcoming" uses the dashboard's rule, so the dashboard number opens exactly these rows.
public class IndexModel(AppDb db) : AppPage(db)
{
    public static readonly string[] Filters = ["current", "upcoming", "all", "idea", "planning", "confirmed", "live", "post_event", "closed"];

    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    public List<Event> All { get; private set; } = [];
    public List<Event> Rows { get; private set; } = [];
    public Dictionary<string, int> StaffCounts { get; private set; } = [];
    public Dictionary<string, int> AttendeeCounts { get; private set; } = [];
    public Func<string, EventRights> Rights { get; private set; } = _ => Access.From(Role.Viewer, null);

    public static string FilterLabel(string f) => f switch { "current" => "Current", "upcoming" => "Upcoming", "all" => "All", _ => Fmt.Label(f) };

    public bool Matches(string f, Event e) => f switch
    {
        "all" => true,
        "current" => e.Status is not (EventStatus.Closed or EventStatus.Cancelled),
        "upcoming" => e.EndDate >= TodayUtc && e.Status is not (EventStatus.Closed or EventStatus.Cancelled),
        _ => Fmt.Code(e.Status).Equals(f, StringComparison.OrdinalIgnoreCase),
    };

    public async Task OnGetAsync()
    {
        View = Filters.Contains(View?.ToLowerInvariant()) ? View!.ToLowerInvariant() : "current";
        All = await Db.Events.Include(e => e.Owner).Include(e => e.Venue).OrderBy(e => e.StartDate).AsNoTracking().ToListAsync();
        StaffCounts = await Db.EventStaff.GroupBy(s => s.EventId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        AttendeeCounts = await Db.Attendees.GroupBy(a => a.EventId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        Rights = await Access.MapAsync(Db, Me);
        var q = (Q ?? "").Trim();
        Rows = All.Where(e => Matches(View, e) && (q.Length == 0 || $"{e.Name} {e.City}".Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        if (View == "closed") Rows.Reverse(); // newest first in the archive
    }
}
