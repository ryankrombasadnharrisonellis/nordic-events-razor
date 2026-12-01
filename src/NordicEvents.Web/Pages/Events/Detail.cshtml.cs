using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Security;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Pages.Events;

// One event: Overview, Tasks, Attendees and Budget so far (the other tabs follow - see PORTING.md).
// The plan numbers (budget, revenue, overview, needs attention) come from PlanCalculator, the same rules as the Node app.
// What someone may see is decided here: hidden tabs are not loaded at all, money is left out when hidden.
public class DetailModel(AppDb db, NordicEvents.Web.Services.EventWriter writer, NordicEvents.Web.Services.TaskService taskService) : AppPage(db)
{
    public static readonly (string Key, string Label, string? Area)[] AllTabs =
        [("overview", "Overview", null), ("tasks", "Tasks", "tasks"), ("budget", "Budget", "budget"), ("attendees", "Attendees", "attendees")];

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
    public List<(string Text, string? Href)> Warnings { get; private set; } = [];
    public PlanCalculator.Plan Plan { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync()) return NotFound();
        if (!Tabs.Any(t => t.Key == Tab)) Tab = "overview";
        if (Tab == "tasks" && CanAssign) await LoadChecklistFormAsync();
        return Page();
    }

    private async Task<bool> LoadAsync()
    {
        // Everything the plan is worked out from, in one go (split into several queries by EF)
        var e = await Db.Events.AsSplitQuery().AsNoTracking()
            .Include(x => x.Owner).Include(x => x.Venue).Include(x => x.Brands).ThenInclude(b => b.Brand)
            .Include(x => x.Tasks).ThenInclude(t => t.Owners).ThenInclude(o => o.User)
            .Include(x => x.Attendees).Include(x => x.Staff).Include(x => x.Hotels).Include(x => x.TravelLegs)
            .Include(x => x.Kit).Include(x => x.Exhibitors).Include(x => x.StockLines).ThenInclude(s => s.Product)
            .Include(x => x.BudgetLines).ThenInclude(b => b.Supplier)
            .Include(x => x.Sessions).ThenInclude(s => s.Speakers).ThenInclude(sp => sp.Speaker)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return false;
        Event = e;
        Id = e.Id;
        Rights = await Access.ForEventAsync(Db, Me, e.Id);
        Tabs = AllTabs.Where(t => t.Area is null || (Rights.Sees(t.Area) && (t.Area != "budget" || Rights.Money))).Select(t => (t.Key, t.Label)).ToList();
        CanRunDesk = Access.CanRunDesk(Me, Rights);
        Plan = PlanCalculator.Compute(e, DateTime.UtcNow);

        // What this person may see: hidden areas are dropped before the page is built
        if (Rights.Sees("tasks"))
            Tasks = e.Tasks.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.SortOrder).ToList();
        if (Rights.Sees("attendees"))
        {
            Attendees = e.Attendees.OrderBy(a => a.LastName).ThenBy(a => a.FirstName).ToList();
            if (!Rights.Money) foreach (var a in Attendees) a.Total = null;
        }
        if (!Rights.Money) { e.BudgetTotal = null; e.TargetRevenue = null; }
        AttendeeCount = Plan.Overview.Registered;
        Paid = Plan.Overview.Paid;
        Pending = Plan.Overview.Pending;

        // Needs attention: the plan's warnings this person may see, each opening the rows it is about
        foreach (var w in Plan.Warnings)
        {
            if (w.Tab is not null && (!Rights.Sees(w.Tab) || (w.Tab == "budget" && !Rights.Money))) continue;
            Warnings.Add((w.Text, WarningLink(w)));
        }
        return true;
    }

    // Where a warning leads, on the tabs that exist in this version (others are shown without a link)
    private static string? WarningLink(PlanCalculator.Warning w)
    {
        var f = w.Filter ?? [];
        string? Get(string k) => f.TryGetValue(k, out var v) ? v as string : null;
        return w.Tab switch
        {
            "tasks" => "?tab=tasks&view=" + (Get("view") ?? "open"),
            "budget" => "?tab=budget",
            "attendees" when Get("payment") == "PENDING" => "?tab=attendees&view=pending",
            "attendees" when Get("view") == "not-converted" => "?tab=attendees&view=not_converted",
            "attendees" => "?tab=attendees",
            _ => null,
        };
    }

    // ── Details and status ──
    public bool CanEditDetails => Access.CanEdit(Me.Role) && (Rights.Full || Rights.CanEditEvent);
    public bool CanChangeStatus => Access.CanEdit(Me.Role) && (Rights.Full || Rights.CanChangeStatus);

    public async Task<IActionResult> OnPostStatusAsync(EventStatus status)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanChangeStatus) return StatusCode(StatusCodes.Status403Forbidden);
        var refused = await writer.ChangeStatusAsync(Event.Id, status, Me);
        if (refused is null) Flash($"Status: {Fmt.Label(status)}.");
        else TempData["Problem"] = refused;
        return Redirect($"/events/{Event.Id}");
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
    public bool CanTick(EventTask t) => NordicEvents.Web.Services.TaskService.Rights(Me, Rights, t).CanTick;
    public bool CanAssign => Rights.Full || (Rights.Custom && Rights.Edits("tasks"));

    // Add / edit records on the tabs (the rules live with each kind in Records/Kinds.cs)
    public bool CanAdd(string kind) => NordicEvents.Web.Records.RecordService.CanOpen(NordicEvents.Web.Records.Kinds.All[kind], Me, Rights, null);
    public bool CanOpen(string kind, object row) => NordicEvents.Web.Records.RecordService.CanOpen(NordicEvents.Web.Records.Kinds.All[kind], Me, Rights, row);
    public List<(string Id, string Name, int Steps)> Checklists { get; private set; } = [];
    public List<User> People { get; private set; } = [];

    public async Task LoadChecklistFormAsync()
    {
        Checklists = (await Db.ChecklistTemplates.OrderBy(t => t.Name).Select(t => new { t.Id, t.Name, Steps = t.Items.Count }).ToListAsync()).Select(t => (t.Id, t.Name, t.Steps)).ToList();
        People = await Db.Users.AsNoTracking().Where(u => u.Active && u.Role != Role.Viewer).OrderBy(u => u.Name).ToListAsync();
    }

    public async Task<IActionResult> OnPostChecklistAsync(string templateId, List<string> ownerIds)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanAssign) return StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var r = await taskService.ApplyChecklistAsync(Event.Id, templateId, ownerIds, Me, Rights);
            Flash(r.Added == 0 ? "Every step of that checklist is already on this event."
                : $"Added {r.Added} tasks{(r.Skipped > 0 ? $" ({r.Skipped} already on the event)" : "")}{(r.Late > 0 ? $", {r.Late} already late and due today" : "")}.");
        }
        catch (NordicEvents.Web.Records.UserError ex) { TempData["Problem"] = ex.Message; }
        catch (NordicEvents.Web.Records.NotAllowed) { return StatusCode(StatusCodes.Status403Forbidden); }
        return Redirect($"/events/{Event.Id}?tab=tasks&view=all");
    }

    public async Task<IActionResult> OnPostTaskAsync(string taskId, bool done)
    {
        if (!await LoadAsync()) return NotFound();
        var task = Tasks.FirstOrDefault(t => t.Id == taskId);
        if (task is null) return NotFound();
        if (!CanTick(task)) return StatusCode(StatusCodes.Status403Forbidden);
        // Conditional: a second click or a second person changes nothing and logs nothing
        await taskService.TickAsync(task, done, Me);
        Flash(done ? $"\"{task.Title}\" done." : $"\"{task.Title}\" opened again.");
        return Redirect($"/events/{Event.Id}?tab=tasks&view={Uri.EscapeDataString(View ?? "open")}{(string.IsNullOrEmpty(Q) ? "" : "&q=" + Uri.EscapeDataString(Q))}#task-{task.Id}");
    }

    // ── Attendees ──
    public static readonly (string Key, string Label)[] AttendeeViews = [("all", "Everyone"), ("expected", "Not checked in"), ("checked_in", "Checked in"), ("pending", "Payment pending"), ("walkins", "Walk-ins"), ("not_converted", "No exchange rate")];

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
                "not_converted" => Plan.Delegates.TryGetValue(a.Id, out var d) && d.NotConverted,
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
