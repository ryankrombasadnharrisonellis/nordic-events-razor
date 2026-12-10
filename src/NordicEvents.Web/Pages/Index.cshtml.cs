using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Pages;

// Dashboard: the next event, the numbers that matter (each one opens the rows behind it), the event schedule,
// the task queue and recent activity. Same rules as GET /dashboard in the Node app.
public class IndexModel(AppDb db) : AppPage(db)
{
    public static readonly (string Key, string Label, string Empty)[] Queues =
        [("overdue", "Overdue", "Nothing is overdue."), ("upcoming", "Coming up", "No open tasks coming up."), ("mine", "My tasks", "Nothing is assigned to you."), ("open", "All open", "No open tasks.")];

    [BindProperty(SupportsGet = true)] public string? Queue { get; set; }
    [BindProperty(SupportsGet = true)] public string? Cal { get; set; } // the calendar's month ("2026-12"), else this month

    public EventCalendar.Month Calendar { get; private set; } = null!;
    public Event? Featured { get; private set; }
    public bool FeaturedIsNow { get; private set; }
    public List<Event> Upcoming { get; private set; } = [];
    public Dictionary<string, (int Done, int Total)> Progress { get; private set; } = [];
    public int UpcomingEvents { get; private set; }
    public int OpenTasks { get; private set; }
    public int OverdueTasks { get; private set; }
    public int MyOpenTasks { get; private set; }
    public int BoxesMoving { get; private set; }
    public List<EventTask> QueueTasks { get; private set; } = [];
    public Dictionary<string, TaskWork.Place?> QueueWork { get; private set; } = []; // where each task gets done
    public int QueueCount { get; private set; }
    public List<Activity> Activity { get; private set; } = [];

    public int CountFor(string key) => key switch { "overdue" => OverdueTasks, "upcoming" => OpenTasks - OverdueTasks, "open" => OpenTasks, _ => MyOpenTasks };

    public async Task OnGetAsync()
    {
        var today = TodayUtc;
        var me = Me.Id;
        if (!Queues.Any(q => q.Key == Queue)) Queue = Access.CanManageEvents(Me.Role) ? "overdue" : "mine";

        // Tasks on events whose Tasks tab is hidden from this person don't count (their own tasks there still do)
        var hidden = await Access.HiddenTaskEventsAsync(Db, Me);
        var open = Db.Tasks.Where(t => t.Status != TaskStatus.Done && t.Event.Status != EventStatus.Cancelled);
        if (hidden.Count > 0) open = open.Where(t => !hidden.Contains(t.EventId) || t.Owners.Any(o => o.UserId == me));
        var overdue = open.Where(t => t.DueDate < today);
        var comingUp = open.Where(t => t.DueDate == null || t.DueDate >= today);
        var mine = open.Where(t => t.Owners.Any(o => o.UserId == me));

        OpenTasks = await open.CountAsync();
        OverdueTasks = await overdue.CountAsync();
        MyOpenTasks = await mine.CountAsync();
        var queue = Queue switch { "overdue" => overdue, "upcoming" => comingUp, "open" => open, _ => mine };
        QueueCount = CountFor(Queue!);
        QueueTasks = await queue
            .Include(t => t.Event).Include(t => t.Owners).ThenInclude(o => o.User)
            .OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id)
            .AsNoTracking().Take(8).ToListAsync();

        var events = await Db.Events.Where(e => e.Status != EventStatus.Cancelled)
            .Include(e => e.Venue).Include(e => e.Brands).ThenInclude(b => b.Brand)
            .OrderBy(e => e.StartDate).AsNoTracking().ToListAsync();
        Progress = (await Db.Tasks.GroupBy(t => t.EventId)
                .Select(g => new { g.Key, Done = g.Count(t => t.Status == TaskStatus.Done), Total = g.Count() }).ToListAsync())
            .ToDictionary(x => x.Key, x => (x.Done, x.Total));
        Upcoming = events.Where(e => e.EndDate >= today && e.Status != EventStatus.Closed).ToList();
        UpcomingEvents = Upcoming.Count;
        Featured = Upcoming.FirstOrDefault(e => e.Status == EventStatus.Live) ?? Upcoming.FirstOrDefault(e => !e.DatesTbc) ?? Upcoming.FirstOrDefault();
        FeaturedIsNow = Featured is not null && Featured.StartDate.Date <= today;

        // Events calendar: every event (not cancelled) by month, the next event filled teal
        var todayDate = DateOnly.FromDateTime(today);
        Calendar = EventCalendar.Build(EventCalendar.ParseMonth(Cal) ?? EventCalendar.FirstOfMonth(todayDate),
            events.Where(e => !e.DatesTbc).Select(e => EventCalendar.ToItem(e, Featured?.Id ?? "")), todayDate);

        var rights = await Access.MapAsync(Db, Me);
        QueueWork = QueueTasks.ToDictionary(t => t.Id, t => TaskWork.For(t, t.Event.IsVirtual, rights(t.EventId)));
        var movingEvents = await Db.Assets.Where(a => a.Status == AssetStatus.InTransit || a.Status == AssetStatus.Returning)
            .Select(a => a.EventId).ToListAsync();
        BoxesMoving = movingEvents.Count(id => NordicEvents.Web.Services.MaterialsService.CanSeeEvent(id, rights));

        // Account access history is available only in the admin log.
        var recent = await Db.Activities.Where(a => a.Entity != "Account").Include(a => a.User).Include(a => a.Event)
            .OrderByDescending(a => a.CreatedAt).AsNoTracking().Take(40).ToListAsync();
        Activity = recent.Where(a => a.EventId is null || !rights(a.EventId).Custom || rights(a.EventId).Areas.Values.All(l => l != Level.Hidden))
            .Take(8).ToList();
    }
}
