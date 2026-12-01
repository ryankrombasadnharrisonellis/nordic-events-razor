using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Security;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Records;

// Every kind of record inside an event: the same fields, rules and wording as the Node app
// (server/routes/records.js RESOURCES + client/src/lib/recordForms.js buildSpec).
public static partial class Kinds
{
    public static readonly Dictionary<string, RecordKind> All = new();
    static Kinds()
    {
        foreach (var k in new[] { Tasks, Attendees, WalkIn, BudgetLines }.Concat(More())) All[k.Key] = k;
    }

    // Filled in by the other parts of this class as more tabs are ported
    private static partial IEnumerable<RecordKind> More();

    private static Opt[] Opts(params string[] values) => values.Select(v => new Opt(v, v)).ToArray();
    private static Opt[] Currencies(Event e) => EventOptions.Currencies.Prepend(e.Currency).Distinct().Select(c => new Opt(c, c)).ToArray();
    private static Opt[] UserOpts(RecordCtx c) => c.Lookups.Users.Select(u => new Opt(u.Id, u.Name)).ToArray();
    private static Opt[] DayOpts(IEnumerable<string> keys) => keys.Select(k => new Opt(k, PlanCalculator.DayName(k))).ToArray();
    public static readonly Regex Email = new(@"^[^\s@]+@[^\s@]+\.[^\s@]+$");

    public static readonly string[] TaskAreas = ["Venue", "Speakers", "Delegates", "Exhibitors", "Hotel", "Travel", "Catering", "Production", "On-site", "Comms", "People", "Budget", "Post-event"];
    public static readonly string[] TaskCategories = [.. TaskAreas, "Design", "Kit", "Pricing", "Marketing", "Sales", "Finance", "Follow-up", "Reporting"];
    public static readonly string[] PractitionerTypes = ["Nutritionist", "Nutritional therapist", "Naturopath", "GP", "Functional medicine practitioner", "Dietitian", "Health coach", "Pharmacist", "Other"];
    public static readonly string[] Tickets = ["Full conference", "Day pass", "Standard", "Early bird", "VIP", "Speaker", "Exhibitor", "Free", "Walk-in"];

    // ── Tasks ──
    // A task is theirs when they're one of its owners. On a new task they may only name themselves.
    private static bool OwnsTask(object row, CurrentUser me) => ((EventTask)row).Owners.Any(o => o.UserId == me.Id);
    private static bool OnlyMe(IReadOnlyDictionary<string, object?> body, CurrentUser me) =>
        body.GetValueOrDefault("ownerIds") is not List<string> ids || ids.Count == 0 || (ids.Count == 1 && ids[0] == me.Id);
    private static readonly Perm OwnTasks = new(Own: OwnsTask, Create: OnlyMe);

    public static readonly RecordKind Tasks = new()
    {
        Key = "tasks", Path = "tasks", Noun = "task", Entity = typeof(EventTask), EntityName = "Task", Tab = "tasks", Anchor = "task",
        Title = "Add a task", EditTitle = _ => "Task", SubmitLabel = "Add task", DeleteLabel = "Delete task", DeleteQuestion = "Delete this task?",
        Perms = { [Role.Staff] = OwnTasks, [Role.Finance] = OwnTasks },
        OwnRule = OwnTasks,
        Fields = c =>
        {
            var current = (c.Row as EventTask)?.Owners.Select(o => o.UserId).ToHashSet() ?? [];
            var assign = c.Rule == Rule.All;
            return
            [
                new() { Name = "title", Label = "Task", Required = true, Wide = true },
                Field.Of<TaskStatus>("status", "Status"),
                Field.Of<Priority>("priority", "Priority"),
                new()
                {
                    Name = "ownerIds", Label = "Owners", Type = FieldType.Multi, Wide = true, Local = true, Disabled = !assign,
                    Options = c.Lookups.Users.Where(u => u.Role != Role.Viewer || current.Contains(u.Id)).Select(u => new Opt(u.Id, u.Name)).ToArray(),
                    Hint = assign ? "Pick one or more people - they all see it under My tasks" : "The event's admin picks who owns a task",
                },
                new() { Name = "dueDate", Label = "Due", Type = FieldType.Date },
                Field.Of<EventPhase>("phase", "When"),
                new() { Name = "category", Label = "Area", Suggestions = TaskCategories },
                new() { Name = "description", Label = "Notes", Type = FieldType.Textarea, Wide = true },
            ];
        },
        Defaults = c => new() { ["status"] = TaskStatus.Todo, ["priority"] = Priority.Medium, ["phase"] = EventPhase.PreEvent, ["ownerIds"] = c.Rule == Rule.All ? new List<string>() : new List<string> { c.Me.Id } },
        // Someone who may only work on their own tasks owns the tasks they add
        Fixed = c => c.Row is null && c.Rule == Rule.Own ? new() { ["ownerIds"] = new List<string> { c.Me.Id } } : [],
        Load = async (db, row) => await db.Entry((EventTask)row).Collection(t => t.Owners).Query().Include(o => o.User).LoadAsync(),
        LocalValue = (row, name) => name == "ownerIds" ? ((EventTask)row).Owners.Select(o => o.UserId).ToList() : null,
        Prepare = s =>
        {
            if (s.Data.TryGetValue("status", out var st) && st is TaskStatus to && !Equals(to, s.Existing?.GetValueOrDefault("status")))
                s.Data["completedAt"] = to == TaskStatus.Done ? DateTime.UtcNow : null;
            return Task.CompletedTask;
        },
        AfterSave = async s =>
        {
            if (s.Body.GetValueOrDefault("ownerIds") is not List<string> want) return false;
            var task = (EventTask)s.Row!;
            var before = await s.Db.TaskOwners.Where(o => o.TaskId == task.Id).Select(o => o.UserId).ToListAsync();
            var after = await TaskOwners.SetAsync(s.Db, task.Id, want);
            if (s.Creating || before.ToHashSet().SetEquals(after)) return false;
            var names = after.Count == 0 ? "nobody" : string.Join(", ", await s.Db.Users.Where(u => after.Contains(u.Id)).OrderBy(u => u.Name).Select(u => u.Name).ToListAsync());
            s.ExtraLog.Add($"Owners of \"{task.Title}\": {names}");
            return true;
        },
        Describe = (r, _) => Task.FromResult($"\"{((EventTask)r).Title}\""),
        Summary = (verb, what, r, before) =>
        {
            if (before is not null && !Equals(r["status"], before["status"]))
                return r["status"] is TaskStatus.Done ? $"Completed {what}" : $"Task {what} moved to {Fmt.Label(r["status"]).ToLowerInvariant()}";
            return $"{verb} task {what}";
        },
    };

    // ── Delegates ──
    private static Field VmsField(Attendee? a, Field f) => a?.FromVms == true
        ? new() { Name = f.Name, Label = f.Label, Type = f.Type, Options = f.Options, Disabled = true, Hint = "From VMS - changed in VMS, comes back on the next sync" }
        : f;

    public static readonly RecordKind Attendees = new()
    {
        Key = "attendees", Path = "attendees", Noun = "delegate", Entity = typeof(Attendee), EntityName = "Attendee", Tab = "attendees", Anchor = "a",
        Title = "Add a delegate", EditTitle = r => $"{((Attendee)r).FirstName} {((Attendee)r).LastName}", SubmitLabel = "Add delegate",
        Subtitle = c => c.Row is Attendee a ? string.Join(" · ", new[] { a.OrderNo, a.Country }.Where(s => !string.IsNullOrEmpty(s))) : "Most delegates come from VMS orders",
        DeleteQuestion = "Remove this delegate completely? To keep them on the list but out of the counts, set Payment to Cancelled instead.",
        // Finance: payment fields. Staff at the desk: walk-ins (check-in itself is its own action)
        Perms = { [Role.Finance] = new(Fields: ["payment", "paymentNote"]), [Role.Staff] = new(Create: (b, _) => b.GetValueOrDefault("isWalkIn") is true) },
        Fields = c =>
        {
            var a = c.Row as Attendee;
            var past = c.Lookups.Events.Where(x => x.Start < c.Event.StartDate).Take(16).Select(x => new Opt(x.Id, x.Name)).ToArray();
            return
            [
                Field.H("Delegate"),
                VmsField(a, new() { Name = "firstName", Label = "First name", Required = true }),
                VmsField(a, new() { Name = "lastName", Label = "Last name", Required = true }),
                VmsField(a, new() { Name = "email", Label = "Email" }),
                new() { Name = "phone", Label = "Phone" },
                VmsField(a, new() { Name = "country", Label = "Country" }),
                new() { Name = "badgeName", Label = "Name on badge", Placeholder = "Same as name" },
                new() { Name = "organisation", Label = "Clinic / practice" },
                new() { Name = "practitionerType", Label = "Practitioner type", Suggestions = PractitionerTypes },
                new() { Name = "salesRepId", Label = "Sales rep", Type = FieldType.Ref, Placeholder = "None", Options = UserOpts(c) },
                Field.H("Order"),
                VmsField(a, new() { Name = "orderNo", Label = "Order no." }),
                VmsField(a, new() { Name = "orderDate", Label = "Order date", Type = FieldType.Date }),
                new() { Name = "payment", Label = "Payment", Type = FieldType.Enum, EnumType = typeof(PaymentStatus), NoEmpty = true, Hint = "Cancelled and Recordings only are greyed out and not counted as attending" },
                new() { Name = "paymentNote", Label = "Payment note" },
                VmsField(a, new() { Name = "currency", Label = "Currency", Type = FieldType.Currency, Options = Currencies(c.Event), Placeholder = "Choose…", IsMoney = true }),
                VmsField(a, new() { Name = "total", Label = "Paid incl. VAT", Type = FieldType.Money, IsMoney = true }),
                Field.H("Attendance"),
                new() { Name = "days", Label = "Days", Type = FieldType.DayMap, DayKeys = PlanCalculator.EventDays(c.Event), Wide = true, Hint = "Everyone comes every day unless you change it (day passes)" },
                new() { Name = "ticketType", Label = "Ticket", Suggestions = Tickets },
                new() { Name = "dietary", Label = "Dietary needs" },
                Field.H("History & notes"),
                new() { Name = "previousEventIds", Label = "Came to before", Type = FieldType.Multi, Wide = true, Options = past, Empty = "No earlier events" },
                new() { Name = "welcomeEmailSentAt", Label = "Welcome email sent", Type = FieldType.Date },
                new() { Name = "welcomeEmailSentBy", Label = "Sent by (initials)" },
                new() { Name = "notes", Label = "Comments", Type = FieldType.Textarea, Wide = true },
                Field.H("On site"),
                new() { Name = "joiningInfoSent", Label = "Joining info sent", Type = FieldType.Enum, EnumType = typeof(YesNoTbc), Options = Field.YesNoTbc, NoEmpty = true },
                new() { Name = "badgePrinted", Label = "Badge printed", Type = FieldType.Enum, EnumType = typeof(YesNoTbc), Options = Field.YesNoTbc, NoEmpty = true },
                Field.Of<RegistrationStatus>("status", "Check-in"),
                new() { Name = "marketingConsent", Label = "Marketing", Type = FieldType.Bool, CheckLabel = "Happy to hear from us" },
            ];
        },
        Defaults = c => new()
        {
            ["status"] = RegistrationStatus.Registered, ["ticketType"] = "Full conference", ["country"] = c.Event.Country, ["payment"] = PaymentStatus.Pending,
            ["joiningInfoSent"] = YesNoTbc.No, ["badgePrinted"] = YesNoTbc.No, ["currency"] = c.Event.Currency,
            ["days"] = System.Text.Json.JsonSerializer.Serialize(PlanCalculator.EventDays(c.Event).ToDictionary(k => k, _ => "YES")),
        },
        Prepare = PrepareAttendee,
        Describe = (r, _) => { var a = (Attendee)r; return Task.FromResult($"{a.FirstName} {a.LastName}{(a.IsWalkIn ? " (walk-in)" : "")}"); },
    };

    private static async Task PrepareAttendee(SaveCtx s)
    {
        var d = s.Data;
        if (s.Merged("total") is not null && s.Merged("currency") is null) d["currency"] = s.Event.Currency;
        // Orders from VMS keep their order details: those are changed in VMS and come back on the next sync
        if (s.Existing?.GetValueOrDefault("fromVms") is true)
            foreach (var k in new[] { "orderNo", "orderDate", "currency", "total", "firstName", "lastName", "email", "country" }) d.Remove(k);
        if (s.Merged("email") is string mail && !Email.IsMatch(mail)) throw new UserError("That email address doesn't look right");
        if (d.GetValueOrDefault("email") is string email)
        {
            d["email"] = email = email.ToLowerInvariant();
            var id = s.Existing?.GetValueOrDefault("id") as string;
            var dupe = await s.Db.Attendees.Where(a => a.EventId == s.Event.Id && a.Email == email && a.Id != id).Select(a => a.FirstName + " " + a.LastName).FirstOrDefaultAsync();
            if (dupe is not null) throw new UserError($"{dupe} is already registered with that email");
        }
        if (s.Creating)
        {
            d["vmsMatchStatus"] = "NOT_SYNCED"; // matched against VMS in the background (see docs/VMS-INTEGRATION.md in the Node repo)
            if (d.GetValueOrDefault("isWalkIn") is true && d.GetValueOrDefault("status") is null) d["status"] = RegistrationStatus.CheckedIn;
        }
        // Keep the check-in time in step with the status
        if (d.GetValueOrDefault("status") is RegistrationStatus.CheckedIn && s.Existing?.GetValueOrDefault("checkedInAt") is null)
        {
            d["checkedInAt"] = DateTime.UtcNow;
            d["checkedInBy"] = s.Me.Name;
        }
        if (d.GetValueOrDefault("status") is RegistrationStatus st && st != RegistrationStatus.CheckedIn) { d["checkedInAt"] = null; d["checkedInBy"] = null; }
    }

    // A walk-in at the desk: registered and checked in straight away
    public static readonly RecordKind WalkIn = new()
    {
        Key = "walk-in", Path = "attendees", Noun = "delegate", Entity = typeof(Attendee), EntityName = "Attendee", Tab = "attendees", Anchor = "a",
        Title = "Walk-in at the desk", Subtitle = _ => "Registers them and checks them in straight away", SubmitLabel = "Check in", NoDelete = true,
        Note = "The delegate is saved to this event. Live customer matching is awaiting the VMS integration.",
        Perms = Attendees.Perms,
        CreateMarks = new Dictionary<string, object?> { ["isWalkIn"] = true },
        Fields = c =>
        [
            new() { Name = "firstName", Label = "First name", Required = true },
            new() { Name = "lastName", Label = "Last name", Required = true },
            new() { Name = "email", Label = "Email" },
            new() { Name = "phone", Label = "Phone" },
            new() { Name = "organisation", Label = "Clinic / practice" },
            new() { Name = "practitionerType", Label = "Practitioner type", Suggestions = PractitionerTypes },
            new() { Name = "payment", Label = "Payment", Type = FieldType.Enum, EnumType = typeof(PaymentStatus), NoEmpty = true, Options = [new("PAID", "Paid"), new("PENDING", "Pending"), new("FOC", "Foc")] },
            new() { Name = "total", Label = $"Paid incl. VAT ({c.Currency})", Type = FieldType.Money, IsMoney = true, Hint = "MobilePay / card at the desk" },
            new() { Name = "dietary", Label = "Dietary needs" },
            new() { Name = "marketingConsent", Label = "Marketing", Type = FieldType.Bool, CheckLabel = "Happy to hear from us" },
        ],
        Defaults = _ => new() { ["payment"] = PaymentStatus.Paid },
        Fixed = c => c.Row is null ? new()
        {
            ["isWalkIn"] = true, ["status"] = RegistrationStatus.CheckedIn, ["ticketType"] = "Walk-in", ["country"] = c.Event.Country, ["currency"] = c.Event.Currency,
        } : [],
        Prepare = PrepareAttendee,
        Describe = Attendees.Describe,
    };

    // ── Cost lines ──
    private static bool IsFinance(CurrentUser me) => me.Role is Role.Finance or Role.Admin;

    public static readonly RecordKind BudgetLines = new()
    {
        Key = "budget-lines", Path = "budget-lines", Noun = "budget line", Entity = typeof(BudgetLine), EntityName = "BudgetLine", Tab = "budget", Anchor = "b",
        Title = "Add a cost line", EditTitle = r => ((BudgetLine)r).Description, SubmitLabel = "Add line",
        Perms = { [Role.Finance] = Perm.Everything },
        Fields = c =>
        {
            var finance = IsFinance(c.Me);
            var status = (c.Row as BudgetLine)?.Status;
            bool Locked(SpendStatus st) => st is SpendStatus.Approved or SpendStatus.Paid && !finance && status != st;
            return
            [
                new() { Name = "category", Label = "Category", Type = FieldType.Enum, EnumType = typeof(BudgetCategory), Required = true, Placeholder = "Choose…" },
                new() { Name = "description", Label = "Item", Required = true, Placeholder = "e.g. Stage, lectern & backdrop" },
                new() { Name = "supplierId", Label = "Supplier", Type = FieldType.Ref, Placeholder = "None", Options = c.Lookups.Suppliers.Select(x => new Opt(x.Id, x.Name, x.Category)).ToArray() },
                new()
                {
                    Name = "status", Label = "Status", Type = FieldType.Enum, EnumType = typeof(SpendStatus), NoEmpty = true,
                    Options = Enum.GetValues<SpendStatus>().Select(x => new Opt(Fmt.Code(x), Fmt.Label(x) + (Locked(x) ? " (Finance only)" : ""), null, Locked(x))).ToArray(),
                    Hint = finance ? "You can approve lines and mark them paid" : "Finance approves lines and marks them paid",
                },
                new() { Name = "qty", Label = "Qty", Type = FieldType.Float, Step = "any" },
                new() { Name = "unitPrice", Label = $"Unit price incl. VAT ({c.Currency})", Type = FieldType.Money, IsMoney = true },
                new() { Name = "planned", Label = $"Total incl. VAT ({c.Currency})", Type = FieldType.Money, IsMoney = true, Hint = "Qty × unit price - or type a total" },
                new() { Name = "vatRate", Label = "VAT rate %", Type = FieldType.Pct, Step = "any", Hint = $"Empty = the event's {c.Event.VatRate * 100:0.##}%. 0 for travel, fees, in-house" },
                new() { Name = "vatDeductible", Label = "VAT we can reclaim %", Type = FieldType.Pct, Step = "any", Hint = c.Event.VatReclaimOn ? "Counted: VAT reclaim is on" : "Not counted: VAT reclaim is off for this event" },
                new() { Name = "paidToDate", Label = "Paid so far", Type = FieldType.Money, IsMoney = true },
                new() { Name = "actual", Label = "Final invoice", Type = FieldType.Money, IsMoney = true },
                new() { Name = "invoiceRef", Label = "Invoice ref" },
                new() { Name = "poNumber", Label = "PO number" },
                new() { Name = "dueDate", Label = "Payment due", Type = FieldType.Date },
                new() { Name = "paidAt", Label = "Paid on", Type = FieldType.Date, Show = new("status", ["PAID"]) },
                new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
            ];
        },
        Defaults = _ => new() { ["status"] = SpendStatus.Estimate },
        Fixed = c => new() { ["currency"] = c.Event.Currency },
        Prepare = s =>
        {
            // Total = qty × unit price when both are given
            if (s.Merged("qty") is decimal q && s.Merged("unitPrice") is decimal u) s.Data["planned"] = Math.Round(q * u, 2);
            if (s.Merged("planned") is null) throw new UserError("Give a total, or a qty and unit price");
            // Finance approves spend and marks it paid
            if (s.Data.GetValueOrDefault("status") is SpendStatus st && st is SpendStatus.Approved or SpendStatus.Paid
                && !Equals(st, s.Existing?.GetValueOrDefault("status")) && !IsFinance(s.Me))
                throw new UserError($"Only Finance can mark a budget line {Fmt.Label(st).ToLowerInvariant()}");
            if (s.Data.GetValueOrDefault("status") is SpendStatus.Paid && s.Existing?.GetValueOrDefault("paidAt") is null && s.Data.GetValueOrDefault("paidAt") is null)
                s.Data["paidAt"] = Values.Midday(DateTime.UtcNow);
            return Task.CompletedTask;
        },
        Describe = (r, _) => { var b = (BudgetLine)r; return Task.FromResult($"{b.Description} ({Fmt.Label(b.Category)})"); },
        Summary = (verb, what, r, before) => before is not null && !Equals(r["status"], before["status"])
            ? $"Budget line \"{r["description"]}\" marked {Fmt.Label(r["status"]).ToLowerInvariant()}" : $"{verb} budget line: {what}",
    };
}

// Task owners: a task can have several owners (TaskOwner) - the Node app's server/lib/task-owners.js
public static class TaskOwners
{
    public static async Task<List<string>> CheckAsync(AppDb db, IEnumerable<string> ids)
    {
        var unique = ids.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (unique.Count > 20) throw new UserError("A task can have up to 20 owners");
        if (unique.Count == 0) return [];
        var found = await db.Users.CountAsync(u => unique.Contains(u.Id) && u.Active);
        if (found != unique.Count) throw new UserError("One of those people no longer has a login");
        return unique;
    }

    // Make the owners of one task exactly these people
    public static async Task<List<string>> SetAsync(AppDb db, string taskId, IEnumerable<string> ids)
    {
        var want = await CheckAsync(db, ids);
        await db.TaskOwners.Where(o => o.TaskId == taskId && !want.Contains(o.UserId)).ExecuteDeleteAsync();
        var have = await db.TaskOwners.Where(o => o.TaskId == taskId).Select(o => o.UserId).ToListAsync();
        foreach (var id in want.Except(have)) db.TaskOwners.Add(new TaskOwner { TaskId = taskId, UserId = id });
        await db.SaveChangesAsync();
        return want;
    }
}
