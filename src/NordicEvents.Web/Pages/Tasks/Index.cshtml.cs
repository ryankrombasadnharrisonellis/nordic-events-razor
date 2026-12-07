using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Pages.Tasks;

// Tasks: every task on every event in one list (the Node app's Tasks page). Anyone who can edit tasks on an event
// picks the owners - one task at a time (its form) or several at once. Everyone else sees the tasks given to them first.
public class IndexModel(AppDb db, TaskService tasks) : AppPage(db)
{
    public static readonly (string Key, string Label)[] Views =
        [("mine", "My tasks"), ("open", "All open"), ("upcoming", "Coming up"), ("overdue", "Overdue"), ("week", "Due in 7 days"), ("noowner", "No owner"), ("done", "Done")];

    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    [BindProperty(SupportsGet = true, Name = "event")] public string? EventId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Owner { get; set; }
    [BindProperty(SupportsGet = true)] public string? Area { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    // Work: the event tab where the task gets done (from its Area), when they can see it
    public sealed record Row(EventTask Task, bool CanAssign, bool CanTick, bool CanOpen, (string Key, string Label)? Work = null);
    public List<Row> All { get; private set; } = [];
    public List<Row> Shown { get; private set; } = [];
    public List<Event> Events { get; private set; } = [];
    public List<Event> AddTo { get; private set; } = [];
    public List<User> People { get; private set; } = [];
    public List<string> Areas { get; private set; } = [];
    public Dictionary<string, int> Counts { get; private set; } = [];
    public bool Manager => Access.CanManageEvents(Me.Role);
    public string CurrentView => View ?? (Manager ? "open" : "mine");
    public bool Assignable => All.Any(r => r.CanAssign);

    private async Task LoadAsync()
    {
        var hidden = await Access.HiddenTaskEventsAsync(Db, Me);
        var list = await Db.Tasks.AsNoTracking().AsSplitQuery()
            .Include(t => t.Owners.OrderBy(o => o.AddedAt)).ThenInclude(o => o.User).Include(t => t.Event)
            .Where(t => t.Event.Status != EventStatus.Cancelled)
            // Tasks on events where Tasks is hidden for them don't show - unless they own them
            .Where(t => !hidden.Contains(t.EventId) || t.Owners.Any(o => o.UserId == Me.Id))
            .ToListAsync();
        var rights = await Access.MapAsync(Db, Me);
        All = list.Select(t =>
        {
            var r = rights(t.EventId);
            var (assign, tick) = TaskService.Rights(Me, r, t);
            return new Row(t, assign, tick, RecordService.CanOpen(Kinds.Tasks, Me, r, t), WorkTab(t, r));
        }).ToList();
        Events = list.Select(t => t.Event).DistinctBy(e => e.Id).OrderBy(e => e.StartDate).ToList();
        var everyone = await Db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.Name).ToListAsync();
        People = everyone.Where(u => u.Role != Role.Viewer || All.Any(r => Owns(r.Task, u.Id))).ToList();
        // Where a new task can go from here: open events where they pick task owners (others add tasks on the event's Tasks tab)
        var open = await Db.Events.AsNoTracking().Where(e => e.Status != EventStatus.Cancelled && e.Status != EventStatus.Closed).OrderBy(e => e.StartDate).ToListAsync();
        AddTo = open.Where(e => rights(e.Id) is var r && (r.Full || (r.Custom && r.Edits("tasks")))).ToList();
        Areas = Kinds.TaskAreas.Concat(list.Select(t => t.Category).OfType<string>()).Distinct().Where(a => list.Any(t => t.Category == a)).ToList();
        Counts = Views.ToDictionary(v => v.Key, v => All.Count(r => InView(v.Key, r.Task)));

        var q = (Q ?? "").Trim();
        Shown = All.Where(r => InView(CurrentView, r.Task)
                && (string.IsNullOrEmpty(EventId) || r.Task.EventId == EventId)
                && (string.IsNullOrEmpty(Owner) || (Owner == "none" ? r.Task.Owners.Count == 0 : Owns(r.Task, Owner)))
                && (string.IsNullOrEmpty(Area) || r.Task.Category == Area)
                && (q.Length == 0 || $"{r.Task.Title} {r.Task.Description} {r.Task.Event.Name} {string.Join(' ', r.Task.Owners.Select(o => o.User.Name))}".Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Shown = CurrentView == "done"
            ? Shown.OrderByDescending(r => r.Task.CompletedAt).ToList()
            : Shown.OrderBy(r => r.Task.DueDate ?? DateTime.MaxValue).ThenBy(r => PriorityOrder(r.Task.Priority)).ToList();
    }

    private static (string Key, string Label)? WorkTab(EventTask t, EventRights r)
    {
        if (t.Status == TaskStatus.Done || Access.TaskTab(t.Category) is not { } area || !r.Sees(area) || (area == "budget" && !r.Money)) return null;
        var tab = NordicEvents.Web.Pages.Events.DetailModel.AllTabs.First(x => x.Area == area);
        return (tab.Key, tab.Label);
    }

    private static int PriorityOrder(Priority p) => p switch { Priority.Urgent => 0, Priority.High => 1, Priority.Medium => 2, _ => 3 };
    public static bool Owns(EventTask t, string userId) => t.Owners.Any(o => o.UserId == userId);
    public static bool Overdue(EventTask t) => t.Status != TaskStatus.Done && t.DueDate is { } d && d < TodayUtc;

    private bool InView(string view, EventTask t) => view switch
    {
        "mine" => Owns(t, Me.Id) && t.Status != TaskStatus.Done,
        "open" => t.Status != TaskStatus.Done,
        "overdue" => Overdue(t),
        "upcoming" => t.Status != TaskStatus.Done && !Overdue(t),
        "week" => t.Status != TaskStatus.Done && t.DueDate is { } d && d - DateTime.UtcNow < TimeSpan.FromDays(7),
        "noowner" => t.Owners.Count == 0 && t.Status != TaskStatus.Done,
        "done" => t.Status == TaskStatus.Done,
        _ => true,
    };

    // This page with these filters (one changed)
    public string Link(string? view = null, string? ev = null, string? owner = null, string? area = null, bool keepQ = true)
    {
        var p = new List<string> { "view=" + Uri.EscapeDataString(view ?? CurrentView) };
        void Add(string k, string? v) { if (!string.IsNullOrEmpty(v)) p.Add($"{k}={Uri.EscapeDataString(v)}"); }
        Add("event", ev ?? EventId); Add("owner", owner ?? Owner); Add("area", area ?? Area);
        if (keepQ) Add("q", Q);
        return "/tasks?" + string.Join("&", p);
    }

    public async Task<IActionResult> OnGetAsync()
    {
        await LoadAsync();
        return Page();
    }

    // "+ Add task": pick the event, then the task form on that event (and back here afterwards)
    public IActionResult OnGetNew(string? addTo, string? back) =>
        string.IsNullOrEmpty(addTo) ? Redirect(Back(back)) : Redirect($"/events/{Uri.EscapeDataString(addTo)}/records/tasks?back={Uri.EscapeDataString(Back(back))}");

    private static string Back(string? back) => back is { Length: > 0 } b && b.StartsWith("/tasks") ? b : "/tasks";

    public async Task<IActionResult> OnPostTickAsync(string taskId, bool done, string? back)
    {
        var t = await Db.Tasks.Include(x => x.Owners).FirstOrDefaultAsync(x => x.Id == taskId);
        if (t is null) return NotFound();
        var rights = await Access.ForEventAsync(Db, Me, t.EventId);
        if (!TaskService.Rights(Me, rights, t).CanTick) return StatusCode(StatusCodes.Status403Forbidden);
        if (await tasks.TickAsync(t, done, Me)) Flash(done ? $"Done: \"{t.Title}\"." : $"\"{t.Title}\" opened again.");
        return Redirect(Back(back) + $"#t-{t.Id}");
    }

    public async Task<IActionResult> OnPostAssignAsync(List<string> taskIds, string? person, string? mode, string? back)
    {
        try
        {
            var clear = person == "none";
            var how = clear ? "clear" : mode ?? "add";
            var n = await tasks.AssignAsync(taskIds, how, clear || string.IsNullOrEmpty(person) ? [] : [person], Me);
            var who = clear ? null : await Db.Users.Where(u => u.Id == person).Select(u => u.Name).FirstOrDefaultAsync();
            var count = $"{taskIds.Distinct().Count()} task{(taskIds.Distinct().Count() > 1 ? "s" : "")}";
            Flash(n == 0 ? "Nothing to change - those tasks already had those owners."
                : who is null ? $"{count} now have no owner."
                : how switch { "replace" => $"{count} now owned by {who} only.", "remove" => $"{who} taken off {count}.", _ => $"{who} added as an owner of {count}." });
        }
        catch (UserError ex) { TempData["Problem"] = ex.Message; }
        catch (NotAllowed) { return StatusCode(StatusCodes.Status403Forbidden); }
        return Redirect(Back(back));
    }
}
