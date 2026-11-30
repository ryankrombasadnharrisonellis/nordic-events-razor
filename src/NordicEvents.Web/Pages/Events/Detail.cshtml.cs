using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Pages.Events;

// One event: Overview, Tasks and Attendees so far (the other tabs follow - see PORTING.md).
// What someone may see is decided here: hidden tabs are not loaded at all, money is left out when hidden.
public class DetailModel(AppDb db) : AppPage(db)
{
    public static readonly (string Key, string Label, string? Area)[] AllTabs =
        [("overview", "Overview", null), ("tasks", "Tasks", "tasks"), ("attendees", "Attendees", "attendees")];

    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    public Event Event { get; private set; } = null!;
    public EventRights Rights { get; private set; } = null!;
    public List<(string Key, string Label)> Tabs { get; private set; } = [];
    public List<EventTask> Tasks { get; private set; } = [];
    public List<Attendee> Attendees { get; private set; } = [];
    public int AttendeeCount { get; private set; }
    public int Paid { get; private set; }
    public int Pending { get; private set; }
    public bool CanRunDesk { get; private set; }
    public List<(string Text, string Href)> Warnings { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync()) return NotFound();
        if (!Tabs.Any(t => t.Key == Tab)) Tab = "overview";
        return Page();
    }

    private async Task<bool> LoadAsync()
    {
        var e = await Db.Events.Include(x => x.Owner).Include(x => x.Venue).Include(x => x.Brands).ThenInclude(b => b.Brand)
            .AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return false;
        Event = e;
        Id = e.Id;
        Rights = await Access.ForEventAsync(Db, Me, e.Id);
        Tabs = AllTabs.Where(t => t.Area is null || Rights.Sees(t.Area)).Select(t => (t.Key, t.Label)).ToList();
        CanRunDesk = Access.CanRunDesk(Me, Rights);

        if (Rights.Sees("tasks"))
            Tasks = await Db.Tasks.Where(t => t.EventId == e.Id).Include(t => t.Owners).ThenInclude(o => o.User)
                .OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.SortOrder).AsNoTracking().ToListAsync();
        if (Rights.Sees("attendees"))
        {
            Attendees = await Db.Attendees.Where(a => a.EventId == e.Id).OrderBy(a => a.LastName).ThenBy(a => a.FirstName).AsNoTracking().ToListAsync();
            if (!Rights.Money) foreach (var a in Attendees) a.Total = null;
            var active = Attendees.Where(a => a.Status is not (RegistrationStatus.Cancelled or RegistrationStatus.Invited or RegistrationStatus.Waitlisted)
                && a.Payment is not PaymentStatus.Cancelled).ToList();
            AttendeeCount = active.Count;
            Paid = active.Count(a => a.Payment == PaymentStatus.Paid);
            Pending = active.Count(a => a.Payment == PaymentStatus.Pending);
        }
        if (!Rights.Money) { e.BudgetTotal = null; e.TargetRevenue = null; }

        // Needs attention: each line opens the rows it is about
        var overdue = Tasks.Count(t => t.Status != TaskStatus.Done && t.DueDate < TodayUtc);
        if (overdue > 0) Warnings.Add(($"{overdue} overdue task{(overdue == 1 ? "" : "s")}", "?tab=tasks&view=overdue"));
        var noOwner = Tasks.Count(t => t.Status != TaskStatus.Done && t.Owners.Count == 0);
        if (noOwner > 0) Warnings.Add(($"{noOwner} open task{(noOwner == 1 ? " has" : "s have")} no owner", "?tab=tasks&view=noowner"));
        if (Pending > 0) Warnings.Add(($"{Pending} delegate payment{(Pending == 1 ? " is" : "s are")} still pending", "?tab=attendees&view=pending"));
        return true;
    }

    // ── Tasks ──
    public static readonly (string Key, string Label)[] TaskViews = [("open", "Open"), ("overdue", "Overdue"), ("mine", "My tasks"), ("noowner", "No owner"), ("done", "Done"), ("all", "All")];

    public IEnumerable<EventTask> ShownTasks()
    {
        var q = (Q ?? "").Trim();
        return Tasks.Where(t => (View ?? "open") switch
            {
                "overdue" => t.Status != TaskStatus.Done && t.DueDate < TodayUtc,
                "mine" => t.Owners.Any(o => o.UserId == Me.Id),
                "noowner" => t.Status != TaskStatus.Done && t.Owners.Count == 0,
                "done" => t.Status == TaskStatus.Done,
                "all" => true,
                _ => t.Status != TaskStatus.Done,
            })
            .Where(t => q.Length == 0 || $"{t.Title} {t.Category} {string.Join(' ', t.Owners.Select(o => o.User.Name))}".Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    // Who may tick a task (Node: taskRights in routes/tasks.js): full access or tasks: edit, or it's theirs
    public bool CanTick(EventTask t) =>
        Access.CanEdit(Me.Role) && (Rights.Full || (Rights.Custom && Rights.Edits("tasks"))
            || (t.Owners.Any(o => o.UserId == Me.Id) && (Rights.Custom ? Rights.Sees("tasks") : Me.Role is Role.Staff or Role.Finance)));

    public async Task<IActionResult> OnPostTaskAsync(string taskId, bool done)
    {
        if (!await LoadAsync()) return NotFound();
        var task = Tasks.FirstOrDefault(t => t.Id == taskId);
        if (task is null) return NotFound();
        if (!CanTick(task)) return StatusCode(StatusCodes.Status403Forbidden);
        var to = done ? TaskStatus.Done : TaskStatus.Todo;
        await using var tx = await Db.Database.BeginTransactionAsync();
        // Conditional: a second click or a second person changes nothing and logs nothing
        var changed = await Db.Tasks.Where(t => t.Id == task.Id && t.Status != to)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, to).SetProperty(t => t.CompletedAt, done ? DateTime.UtcNow : null));
        if (changed > 0)
        {
            Db.Activities.Add(new Activity
            {
                EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "Task", EntityId = task.Id,
                Summary = done ? $"Completed \"{task.Title}\"" : $"Task \"{task.Title}\" moved to to do",
            });
            await Db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        Flash(done ? $"\"{task.Title}\" done." : $"\"{task.Title}\" opened again.");
        return Redirect($"/events/{Event.Id}?tab=tasks&view={Uri.EscapeDataString(View ?? "open")}{(string.IsNullOrEmpty(Q) ? "" : "&q=" + Uri.EscapeDataString(Q))}#task-{task.Id}");
    }

    // ── Attendees ──
    public static readonly (string Key, string Label)[] AttendeeViews = [("all", "Everyone"), ("expected", "Not checked in"), ("checked_in", "Checked in"), ("pending", "Payment pending"), ("walkins", "Walk-ins")];

    public static bool Checkable(Attendee a) =>
        a.Status is RegistrationStatus.Registered or RegistrationStatus.NoShow && a.Payment is not (PaymentStatus.Cancelled or PaymentStatus.RecordingsOnly);

    public IEnumerable<Attendee> ShownAttendees()
    {
        var q = (Q ?? "").Trim();
        return Attendees.Where(a => (View ?? "all") switch
            {
                "expected" => Checkable(a),
                "checked_in" => a.Status == RegistrationStatus.CheckedIn,
                "pending" => a.Payment == PaymentStatus.Pending,
                "walkins" => a.IsWalkIn,
                _ => true,
            })
            .Where(a => q.Length == 0 || $"{a.FirstName} {a.LastName} {a.Email} {a.Organisation} {a.OrderNo}".Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<IActionResult> OnPostCheckInAsync(string attendeeId)
    {
        if (!await LoadAsync()) return NotFound();
        if (!Access.CanEdit(Me.Role) || !CanRunDesk) return StatusCode(StatusCodes.Status403Forbidden);
        var a = Attendees.FirstOrDefault(x => x.Id == attendeeId);
        if (a is null) return NotFound();
        await using var tx = await Db.Database.BeginTransactionAsync();
        // One conditional update: two desks at once → one check-in, one activity row (same rule as the Node app)
        var changed = await Db.Attendees
            .Where(x => x.Id == a.Id && (x.Status == RegistrationStatus.Registered || x.Status == RegistrationStatus.NoShow)
                && x.Payment != PaymentStatus.Cancelled && x.Payment != PaymentStatus.RecordingsOnly)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, RegistrationStatus.CheckedIn)
                .SetProperty(x => x.CheckedInAt, DateTime.UtcNow).SetProperty(x => x.CheckedInBy, Me.Name));
        if (changed > 0)
        {
            Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "checked_in", Entity = "Attendee", EntityId = a.Id, Summary = $"Checked in {a.FirstName} {a.LastName}" });
            await Db.SaveChangesAsync();
            Flash($"{a.FirstName} {a.LastName} checked in.");
        }
        else Flash(a.Status == RegistrationStatus.CheckedIn ? $"{a.FirstName} {a.LastName} was already checked in." : $"{a.FirstName} {a.LastName} needs an active registration to check in.");
        await tx.CommitAsync();
        return Redirect($"/events/{Event.Id}?tab=attendees&view={Uri.EscapeDataString(View ?? "all")}{(string.IsNullOrEmpty(Q) ? "" : "&q=" + Uri.EscapeDataString(Q))}#a-{a.Id}");
    }
}
