using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Staff;

// Staff directory (the Node app's Staff page): find team members and open their event plans for attendance,
// hotels and travel. Each event's Staff & travel tab is where they're planned.
public class IndexModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Team { get; set; }
    [BindProperty(SupportsGet = true)] public bool Upcoming { get; set; }

    public sealed record Person(User User, List<Event> Upcoming);
    public List<Person> All { get; private set; } = [];
    public List<Person> Shown { get; private set; } = [];
    public List<string> Teams { get; private set; } = [];

    // What each login can do, in plain words
    public static readonly Dictionary<Role, (string Text, string Hint, string Tone)> Logins = new()
    {
        [Role.Admin] = ("Admin", "Can change everything, including who has access", "blue"),
        [Role.EventManager] = ("Event manager", "Creates and runs events", "blue"),
        [Role.Staff] = ("Team member", "Works on the events they are added to", "green"),
        [Role.Finance] = ("Finance", "Budgets, costs and invoices", "green"),
        [Role.Viewer] = ("Read only", "Can look but not change anything", "grey"),
    };

    public async Task OnGetAsync()
    {
        var users = await Db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.Name).ToListAsync();
        var today = TodayUtc;
        var slots = await (from s in Db.EventStaff
                           join e in Db.Events on s.EventId equals e.Id
                           where s.UserId != null && s.Status != AttendanceStatus.Declined && e.Status != EventStatus.Cancelled && e.EndDate >= today
                           select new { s.UserId, Event = e }).AsNoTracking().ToListAsync();
        var rights = await Access.MapAsync(Db, Me);
        All = users.Select(u => new Person(u, slots.Where(x => x.UserId == u.Id && rights(x.Event.Id).Sees("staff")).Select(x => x.Event).OrderBy(e => e.StartDate).ToList())).ToList();
        Teams = users.Select(u => u.Department).OfType<string>().Distinct().Order().ToList();
        var q = (Q ?? "").Trim();
        Shown = All.Where(p => (string.IsNullOrEmpty(Team) || p.User.Department == Team) && (!Upcoming || p.Upcoming.Count > 0)
            && (q.Length == 0 || new[] { p.User.Name, p.User.Department, p.User.JobTitle, p.User.HomeCity }.Concat(p.Upcoming.Select(e => e.Name))
                .Any(v => v?.Contains(q, StringComparison.OrdinalIgnoreCase) == true))).ToList();
    }
}
