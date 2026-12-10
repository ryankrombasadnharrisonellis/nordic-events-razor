using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Pages.Events;

// One event with every tab (the Node app's EventDetail): Overview, Tasks, Venue, Staff, Agenda & speakers, Food,
// Event materials, Budget, Attendees, Pricing & orders, Post-event, Files & notes. The plan numbers come from
// PlanCalculator. What someone may see is decided here: hidden tabs are emptied before the page is built and money is
// blanked when it's hidden. Records are added / edited on /events/{id}/records/...; small changes (a Yes / No cell,
// a status) go through OnPostSet with the same rules.
// A Yes / No / TBC cell on a tab: a button that moves it on (Yes → No → TBC), or a badge when it can't be changed here
public sealed record YnCell(string Kind, string RowId, string Field, string? Day, string Value, bool Editable, string Back, bool IsBool = false);

// One field changed straight on a tab (a status dropdown, a quantity box); a plain value when it can't be changed here
public sealed record SetCell(string Kind, string RowId, string Field, string? Value, IReadOnlyList<NordicEvents.Web.Records.Opt>? Options, string Back, string Label, bool Editable, string Display, int Min = 0);

public class DetailModel(AppDb db, EventWriter writer, TaskService taskService, RecordService records, MaterialsService materials) : AppPage(db)
{
    public static readonly (string Key, string Label, string? Area)[] AllTabs =
    [
        ("overview", "Overview", null), ("tasks", "Tasks", "tasks"), ("venue", "Venue", "venue"), ("staff", "Staff", "staff"), ("agenda", "Agenda & speakers", "agenda"),
        ("food", "Food", "food"), ("kit", "Event materials", "kit"), ("budget", "Budget", "budget"), ("attendees", "Attendees", "attendees"),
        ("sales", "Pricing & orders", "sales"), ("post", "Post-event", "post"), ("files", "Files & notes", "files"),
    ];

    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Only { get; set; } // a filter from Needs attention (e.g. rooms-to-book, slides, clash)
    [BindProperty(SupportsGet = true)] public string? Day { get; set; }
    [BindProperty(SupportsGet = true)] public string? Ids { get; set; }
    [BindProperty(SupportsGet = true, Name = "task")] public string? TaskId { get; set; } // opened from a task (TaskWork): shown at the top
    [BindProperty(SupportsGet = true)] public string? From { get; set; } // "tasks" = opened from the Tasks page

    public Event Event { get; private set; } = null!;
    public EventRights Rights { get; private set; } = null!;
    public List<(string Key, string Label)> Tabs { get; private set; } = [];
    public List<EventTask> Tasks { get; private set; } = [];
    public List<Attendee> Attendees { get; private set; } = [];
    public int AttendeeCount { get; private set; }
    public int Paid { get; private set; }
    public int Pending { get; private set; }
    public List<(string Text, string? Href)> Warnings { get; private set; } = [];
    public PlanCalculator.Plan Plan { get; private set; } = null!;
    public Dictionary<string, MaterialBookings.Clash> Clashes { get; private set; } = [];
    public List<Asset> Assets { get; private set; } = [];
    public List<Shipment> Shipments { get; private set; } = [];
    public List<Supplier> Suppliers { get; private set; } = [];
    public Dictionary<string, (string? Photo, string? Color)> StaffPhotos { get; private set; } = [];
    public List<Venue> Venues { get; private set; } = [];
    public EventTask? WorkingOn { get; private set; }

    // This page as it is now (forms come back here)
    public string Here => Request.Path + Request.QueryString;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync()) return NotFound();
        if (!Tabs.Any(t => t.Key == Tab)) Tab = "overview";
        if (Tab == "tasks" && CanAssign) await LoadChecklistFormAsync();
        if (Tab == "kit")
        {
            // Boxes going to, at, or back from this event: linked now, or with a trip for it (a box home again isn't linked)
            var eid = Event.Id;
            Assets = await Db.Assets.AsNoTracking().Include(a => a.CatalogueItem)
                .Include(a => a.Movements.Where(m => m.EventId == eid).OrderBy(m => m.CreatedAt))
                .Where(a => a.EventId == eid || a.Movements.Any(m => m.EventId == eid)).OrderBy(a => a.AssetTag).ToListAsync();
            var rights = await Access.MapAsync(Db, Me);
            Shipments = (await Db.Shipments.AsNoTracking().Include(s => s.Parcels).ThenInclude(p => p.Asset)
                .Where(s => s.EventId == Event.Id).OrderBy(s => s.Number).ToListAsync())
                .Where(s => s.Parcels.All(p => MaterialsService.CanSeeEvent(p.Asset?.EventId, rights))).ToList();
        }
        if (Tab is "staff" or "agenda" && Rights.Sees("staff"))
        {
            var ids = Event.Staff.Select(p => p.UserId).OfType<string>().Distinct().ToArray();
            if (ids.Length > 0)
                StaffPhotos = await Db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
                    .Select(u => new { u.Id, u.PhotoUrl, u.AvatarColor }).ToDictionaryAsync(u => u.Id, u => (u.PhotoUrl, u.AvatarColor));
        }
        if (Tab == "post") Suppliers = await Db.Suppliers.AsNoTracking().OrderBy(s => s.Name).ToListAsync();
        if (Tab == "venue" && CanEditVenue) Venues = await Db.Venues.AsNoTracking().OrderBy(v => v.Name).ToListAsync();
        // The task this tab was opened from: theirs to tick off here (only one they may see)
        WorkingOn = Event.Tasks.FirstOrDefault(t => t.Id == TaskId && (Rights.Sees("tasks") || t.Owners.Any(o => o.UserId == Me.Id)));
        return Page();
    }

    private async Task<bool> LoadAsync()
    {
        // Everything the plan is worked out from, in one go (split into several queries by EF)
        var e = await Db.Events.AsSplitQuery().AsNoTracking()
            .Include(x => x.Owner).Include(x => x.Venue).Include(x => x.Brands).ThenInclude(b => b.Brand)
            .Include(x => x.Tasks).ThenInclude(t => t.Owners).ThenInclude(o => o.User)
            .Include(x => x.Attendees).Include(x => x.Staff).ThenInclude(p => p.Speaker).Include(x => x.Hotels).Include(x => x.TravelLegs)
            .Include(x => x.Kit).ThenInclude(k => k.CatalogueItem).Include(x => x.Exhibitors).Include(x => x.StockLines).ThenInclude(s => s.Product)
            .Include(x => x.BudgetLines).ThenInclude(b => b.Supplier)
            .Include(x => x.Sessions).ThenInclude(s => s.Speakers).ThenInclude(sp => sp.Speaker)
            .Include(x => x.Catering).ThenInclude(c => c.Supplier).Include(x => x.Comments).ThenInclude(c => c.User).Include(x => x.Documents)
            .Include(x => x.Offers).ThenInclude(o => o.Product)
            .Include(x => x.Leads).Include(x => x.Reviews).ThenInclude(r => r.Supplier)
            .Include(x => x.Reviews).ThenInclude(r => r.Venue).Include(x => x.Reviews).ThenInclude(r => r.User).Include(x => x.Report)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return false;
        Event = e;
        Id = e.Id;
        Rights = await Access.ForEventAsync(Db, Me, e.Id);
        Tabs = AllTabs.Where(t => t.Area is null || (Rights.Sees(t.Area) && (t.Area != "budget" || Rights.Money) && (t.Area != "venue" || !e.IsVirtual)))
            .Select(t => (t.Key, t.Label)).ToList();
        Plan = PlanCalculator.Compute(e, DateTime.UtcNow);

        // Catalogue items another event also holds on overlapping dates (Node adds these to the plan's warnings)
        var itemIds = e.Kit.Select(k => k.CatalogueItemId).OfType<string>().Distinct().ToList();
        Clashes = MaterialBookings.EventClashes(e, await MaterialBookings.CommitmentsAsync(Db, itemIds));
        var warnings = Plan.Warnings.ToList();
        var shortItems = e.Kit.Where(k => Clashes.GetValueOrDefault(k.Id)?.Short == true).Select(k => k.CatalogueItemId).Distinct().Count();
        if (shortItems > 0)
        {
            var who = Clashes.Values.Where(c => c.Short).SelectMany(c => c.Holders.Select(h => h.Name)).Distinct().ToList();
            warnings.Insert(0, new($"{shortItems} material{(shortItems > 1 ? "s are" : " is")} short for these dates{(who.Count > 0 ? $" - also booked by {string.Join(", ", who.Take(2))}{(who.Count > 2 ? $" +{who.Count - 2} more" : "")}" : "")}", "kit", new() { ["view"] = "clashes" }));
        }

        // What this person may see: hidden areas are emptied before the page is built
        if (Rights.Sees("tasks")) Tasks = e.Tasks.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.SortOrder).ToList();
        if (Rights.Sees("attendees")) Attendees = e.Attendees.OrderBy(a => a.LastName).ThenBy(a => a.FirstName).ToList();
        if (!Rights.Sees("staff")) { e.Staff = []; e.Hotels = []; e.TravelLegs = []; }
        if (!Rights.Sees("agenda")) e.Sessions = [];
        if (!Rights.Sees("food")) e.Catering = [];
        if (!Rights.Sees("kit")) { e.Kit = []; e.StockLines = []; Clashes = []; }
        if (!Rights.Sees("sales")) { e.Offers = []; e.Exhibitors = []; }
        if (!Rights.Sees("post")) { e.Leads = []; e.Reviews = []; e.Report = null; }
        if (!Rights.Sees("files")) { e.Documents = []; e.Comments = []; }
        if (!Rights.Money)
        {
            e.BudgetTotal = null; e.TargetRevenue = null; e.DinnerFoodTotal = null; e.DinnerDrinksTotal = null; e.DelegatePackageRate = null;
            e.StaffPackageRate = null; e.VenueQuoteMeetings = null; e.VenueQuoteRooms = null;
            foreach (var a in Attendees) a.Total = null;
            foreach (var p in e.Staff) { p.Fee = null; p.TravelCost = null; }
            foreach (var t in e.TravelLegs) t.Cost = null;
            foreach (var h in e.Hotels) h.PackagePrice = null;
            foreach (var c in e.Catering) { c.CostPerHead = null; c.TotalCost = null; }
            foreach (var k in e.Kit) k.Cost = null;
            foreach (var x in e.Exhibitors) x.FeeExclVat = null;
            foreach (var o in e.Offers) o.EventPrice = 0;
        }
        AttendeeCount = Plan.Overview.Registered;
        Paid = Plan.Overview.Paid;
        Pending = Plan.Overview.Pending;

        // Needs attention: the plan's warnings this person may see, each opening the rows it is about.
        // A cancelled event has nothing left to chase (no "loss" or booking reminders).
        if (e.Status == EventStatus.Cancelled) warnings.Clear();
        foreach (var w in warnings)
        {
            if (w.Tab is not null && (!Rights.Sees(w.Tab) || (w.Tab == "budget" && !Rights.Money))) continue;
            Warnings.Add((w.Text, WarningLink(w)));
        }
        return true;
    }

    // Where a warning leads (the tab, with the rows it is about)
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
            "staff" when Get("view") is "rooms-to-book" or "tbc-nights" => $"?tab=staff&view=nights&only={Get("view")}",
            "staff" when Get("view") == "travel-to-book" => "?tab=staff&view=flights&only=travel-to-book",
            "staff" => "?tab=staff&view=days",
            "agenda" when f.TryGetValue("sessions", out var s) && s is IEnumerable<string> ids => $"?tab=agenda&only=clash&ids={string.Join(",", ids)}",
            "agenda" when Get("slides") == "missing" => "?tab=agenda&only=slides",
            "agenda" when Get("speaker") == "none" => "?tab=agenda&only=speaker",
            "agenda" => "?tab=agenda",
            "kit" => "?tab=kit&view=clashes",
            _ => null,
        };
    }

    // A Yes / No / TBC day map (jsonb) as a dictionary
    public static Dictionary<string, string> Map(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    // ── Settings (packages, VAT & rates, delivery, stock): everything for those who change the details, rates for finance ──
    public bool CanOpenSettings => CanEditDetails || (Access.CanEdit(Me.Role) && Me.Role == Role.Finance && (!Rights.Custom || Rights.Edits("budget")));
    public string SettingsLink => $"/events/{Event.Id}/settings?back={Uri.EscapeDataString(Here)}";

    // ── Agenda: mark as final (Node: agendaLocked - details rights, or agenda: edit on a custom grant) ──
    public bool CanLockAgenda => Access.CanEdit(Me.Role) && (Rights.Full || Rights.CanEditEvent || (Rights.Custom && Rights.Edits("agenda")));

    public async Task<IActionResult> OnPostAgendaLockAsync(bool locked)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanLockAgenda) return StatusCode(StatusCodes.Status403Forbidden);
        // Conditional: locking twice (or two people at once) changes it once and logs once
        var n = locked
            ? await Db.Events.Where(x => x.Id == Event.Id && x.AgendaLockedAt == null).ExecuteUpdateAsync(x => x.SetProperty(e => e.AgendaLockedAt, DateTime.UtcNow))
            : await Db.Events.Where(x => x.Id == Event.Id && x.AgendaLockedAt != null).ExecuteUpdateAsync(x => x.SetProperty(e => e.AgendaLockedAt, (DateTime?)null));
        if (n > 0)
        {
            Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "Event", EntityId = Event.Id, Summary = "Updated agenda lock" });
            await Db.SaveChangesAsync();
            Flash(locked ? "Agenda marked as final." : "Agenda unlocked.");
        }
        return Redirect($"/events/{Event.Id}?tab=agenda");
    }

    // ── Venue tab: which venue, a new one for the directory, and the booking (Event settings, venue part) ──
    // Those who change the event's details, and anyone who edits the Venue area (custom access, or an open Venue task)
    public bool CanEditVenue => Access.CanEdit(Me.Role) && !Event.IsVirtual && (Rights.Full || Rights.CanEditEvent || Rights.Edits("venue"));
    public string VenueBookingLink => $"/events/{Event.Id}/settings?section=venue&back={Uri.EscapeDataString(VenueTab)}";
    private string VenueTab => $"/events/{Event.Id}?tab=venue{(WorkingOnId is { } t ? "&task=" + t : "")}";
    private string? WorkingOnId => Request.HasFormContentType ? Request.Form["task"].FirstOrDefault() : TaskId;

    public async Task<IActionResult> OnPostVenueAsync(string? venueId, string? newName, string? newAddress, string? newCity, string? newCountry)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanEditVenue) return StatusCode(StatusCodes.Status403Forbidden);
        static string? Text(string? x) => string.IsNullOrWhiteSpace(x) ? null : x.Trim();
        Venue? v = null;
        if (venueId == EventInput.NewVenue)
        {
            if (Text(newName) is not { } name || Text(newCity) is not { } city || Text(newCountry) is not { } country)
            {
                TempData["Problem"] = "Give the new venue a name, city and country.";
                return Redirect(VenueTab);
            }
            if (name.Length > 120 || city.Length > 80 || country.Length > 80 || (newAddress?.Length ?? 0) > 200)
            {
                TempData["Problem"] = "That's too long for a venue name, address, city or country.";
                return Redirect(VenueTab);
            }
            v = new Venue { Name = name, City = city, Country = country, Address = Text(newAddress) };
            Db.Venues.Add(v);
        }
        else if (!string.IsNullOrEmpty(venueId) && (v = await Db.Venues.FirstOrDefaultAsync(x => x.Id == venueId)) is null)
        {
            TempData["Problem"] = "That venue no longer exists - pick another.";
            return Redirect(VenueTab);
        }

        var row = await Db.Events.FirstAsync(x => x.Id == Event.Id);
        if (row.VenueId == v?.Id) { Flash("Nothing to change."); return Redirect(VenueTab); }
        var countryBefore = row.Country;
        row.VenueId = v?.Id;
        if (v is not null) { row.City = v.City; row.Country = v.Country; }
        row.UpdatedAt = DateTime.UtcNow;
        Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "Event", EntityId = Event.Id,
            Summary = v is null ? "Venue set back to not decided" : $"Venue: {v.Name}, {v.City}" });
        await Db.SaveChangesAsync();
        Flash(v is null ? "Venue set back to not decided."
            : v.Country != countryBefore && !string.IsNullOrEmpty(countryBefore) ? $"Venue saved: {v.Name}. It is in {v.Country} - check the event's time zone with Edit event."
            : $"Venue saved: {v.Name}.");
        return Redirect(VenueTab);
    }

    // What the venue needs to know: people per day and dietary needs (for "Send final numbers…")
    public List<(string Need, int Count)> DietaryNeeds() =>
        Attendees.Where(a => !NotComing(a)).Select(a => a.Dietary).Concat(Event.Staff.Where(p => p.Status != AttendanceStatus.Declined).Select(p => p.Dietary))
            .Select(d => d?.Trim()).Where(d => !string.IsNullOrEmpty(d) && !d.Equals("none", StringComparison.OrdinalIgnoreCase))
            .GroupBy(d => d!, StringComparer.OrdinalIgnoreCase).Select(g => (g.First()!, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Item1).ToList();

    // ── Details and status ──
    public bool CanEditDetails => Access.CanEdit(Me.Role) && (Rights.Full || Rights.CanEditEvent);
    public bool CanDelete => Access.CanManageEvents(Me.Role);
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

    // ── Records on the tabs ──
    public YnCell Yn(string kind, object row, string rowId, string field, string? value, string? day = null, bool isBool = false) =>
        new(kind, rowId, field, day, value ?? "TBC", CanSet(kind, row, field), Here, isBool);

    public SetCell Cell(string kind, object row, string rowId, string field, string? value, string label, string display, IReadOnlyList<Opt>? options = null, int min = 0) =>
        new(kind, rowId, field, value, options, Here, label, CanSet(kind, row, field), display, min);

    public bool CanAdd(string kind) => RecordService.CanOpen(Kinds.All[kind], Me, Rights, null);
    public bool CanOpen(string kind, object row) => RecordService.CanOpen(Kinds.All[kind], Me, Rights, row);
    public string AddLink(string kind, string? query = null) => $"/events/{Event.Id}/records/{kind}?back={Uri.EscapeDataString(Here)}{(query is null ? "" : "&" + query)}";
    public string EditLink(string kind, string rowId) => $"/events/{Event.Id}/records/{kind}/{rowId}?back={Uri.EscapeDataString(Here)}";

    // May this person change this one field on this row from the tab (a Yes / No cell, a status, a quantity)?
    public bool CanSet(string kind, object row, string field)
    {
        var k = Kinds.All[kind];
        if (!RecordService.CanOpen(k, Me, Rights, row)) return false;
        var ctx = new RecordCtx { Event = Event, Me = Me, Rights = Rights, Lookups = new(), Row = row, Rule = RecordService.RuleFor(k, Me, Rights) };
        return RecordService.Editable(k, ctx).Any(f => f.Name == field);
    }

    // One field on one record, with the same rules as its form. value = the new value; day = a day in a Yes / No / TBC grid.
    public async Task<IActionResult> OnPostSetAsync(string kind, string rowId, string field, string? value, string? day, string? back)
    {
        if (!await LoadAsync()) return NotFound();
        if (RecordService.Find(kind) is not { } k || !Rights.Sees(k.Area)) return NotFound();
        var row = await records.LoadAsync(k, Event.Id, rowId);
        if (row is null) return NotFound();
        var ctx = new RecordCtx { Event = Event, Me = Me, Rights = Rights, Lookups = await records.LookupsAsync(), Row = row, Rule = RecordService.RuleFor(k, Me, Rights) };
        var f = RecordService.Editable(k, ctx).FirstOrDefault(x => x.Name == field);
        if (f is null || !RecordService.CanOpen(k, Me, Rights, row)) return StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            object? parsed;
            if (f.Type == FieldType.DayMap)
            {
                if (day is null || value is not ("YES" or "NO" or "TBC")) return BadRequest();
                var pairs = RecordService.FormValue(f, RecordService.Get(row, f), Event).Where(p => !p.StartsWith(day + "=")).Append($"{day}={value}").ToArray();
                parsed = RecordService.ParseValue(f, pairs, Event);
            }
            else parsed = RecordService.ParseValue(f, value is null ? [] : [value], Event);
            if (f.Required && parsed is null) throw new UserError($"{f.Label} is needed");
            await records.UpdateAsync(k, ctx, row, new Dictionary<string, object?> { [field] = parsed });
        }
        catch (UserError ex)
        {
            if (Quiet) return new ContentResult { StatusCode = 400, Content = ex.Message, ContentType = "text/plain; charset=utf-8" };
            TempData["Problem"] = ex.Message;
        }
        catch (NotAllowed) { return StatusCode(StatusCodes.Status403Forbidden); }
        // Saved from a dropdown on the tab (js/site.js form[data-live]): the page refreshes itself in place
        if (Quiet) return new NoContentResult();
        return Redirect(LocalBack(back) + $"#{k.Anchor}-{rowId}");
    }

    private bool Quiet => Request.Headers["X-Quiet"] == "1";

    private string LocalBack(string? back) =>
        back is { Length: > 0 } b && b.StartsWith('/') && !b.StartsWith("//") && !b.StartsWith("/\\") ? b : $"/events/{Event.Id}?tab={Tab ?? "overview"}";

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

    public bool CanTick(EventTask t) => TaskService.Rights(Me, Rights, t).CanTick;
    public bool CanAssign => Rights.Full || (Rights.Custom && Rights.Edits("tasks"));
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
        catch (UserError ex) { TempData["Problem"] = ex.Message; }
        catch (NotAllowed) { return StatusCode(StatusCodes.Status403Forbidden); }
        return Redirect($"/events/{Event.Id}?tab=tasks&view=all");
    }

    public async Task<IActionResult> OnPostTaskAsync(string taskId, bool done, string? back)
    {
        if (!await LoadAsync()) return NotFound();
        var task = Event.Tasks.FirstOrDefault(t => t.Id == taskId && (Rights.Sees("tasks") || t.Owners.Any(o => o.UserId == Me.Id)));
        if (task is null) return NotFound();
        if (!CanTick(task)) return StatusCode(StatusCodes.Status403Forbidden);
        // Conditional: a second click or a second person changes nothing and logs nothing
        await taskService.TickAsync(task, done, Me);
        Flash(done ? $"\"{task.Title}\" done." : $"\"{task.Title}\" opened again.");
        // Ticked where the work is done (the task at the top of a tab): stay there
        if (back is not null && back.StartsWith($"/events/{Event.Id}?")) return Redirect(back);
        return Redirect($"/events/{Event.Id}?tab=tasks&view={Uri.EscapeDataString(View ?? "open")}{(string.IsNullOrEmpty(Q) ? "" : "&q=" + Uri.EscapeDataString(Q))}#task-{task.Id}");
    }

    // ── Attendees ──
    public static readonly (string Key, string Label)[] AttendeeViews = [("all", "Everyone"), ("pending", "Payment pending"), ("not_coming", "Not coming"), ("walkins", "Walk-ins"), ("not_converted", "No exchange rate")];

    // Nobody is checked in: anyone who has paid (or is paying) is coming unless they tell us (Ryan, 3 Dec).
    // "Not coming" = the payment was cancelled or they only bought the recordings.
    public static bool NotComing(Attendee a) => a.Payment is PaymentStatus.Cancelled or PaymentStatus.RecordingsOnly;

    public IEnumerable<Attendee> ShownAttendees()
    {
        var q = (Q ?? "").Trim();
        return Attendees.Where(a => (View ?? "all") switch
            {
                "not_coming" => NotComing(a),
                "pending" => a.Payment == PaymentStatus.Pending,
                "walkins" => a.IsWalkIn,
                "not_converted" => Plan.Delegates.TryGetValue(a.Id, out var d) && d.NotConverted,
                _ => true,
            })
            .Where(a => q.Length == 0 || $"{a.FirstName} {a.LastName} {a.Email} {a.Organisation} {a.OrderNo}".Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    // ── Files & notes ──
    public bool CanPostNotes => Access.CanEdit(Me.Role) && (!Rights.Custom || Rights.Edits("files"));

    public async Task<IActionResult> OnPostCommentAsync(string? body, string? formId)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanPostNotes) return StatusCode(StatusCodes.Status403Forbidden);
        body = body?.Trim();
        if (string.IsNullOrEmpty(body)) { TempData["Problem"] = "Write a note before posting"; return Redirect($"/events/{Event.Id}?tab=files"); }
        // The form's id becomes the note's id: posting the same form twice adds one note
        var id = formId is not null && System.Text.RegularExpressions.Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Data.Ids.New();
        if (!await Db.Comments.AnyAsync(c => c.Id == id))
        {
            Db.Comments.Add(new Comment { Id = id, EventId = Event.Id, UserId = Me.Id, Body = body.Length > 5000 ? body[..5000] : body });
            Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "created", Entity = "Comment", EntityId = id, Summary = "Posted a team note" });
            try { await Db.SaveChangesAsync(); Flash("Note posted."); }
            catch (DbUpdateException) { /* the same form sent twice at once: already posted */ }
        }
        return Redirect($"/events/{Event.Id}?tab=files#n-{id}");
    }

    public async Task<IActionResult> OnPostDocumentAsync(IFormFile? attachment, string? name, string? formId)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanPostNotes) return StatusCode(403);
        var back = $"/events/{Event.Id}?tab=files";
        const int uploadLimit = 15 * 1024 * 1024;
        if (attachment is null || attachment.Length == 0 || attachment.Length > uploadLimit)
        {
            TempData["Problem"] = "Choose a file up to 15 MB.";
            return Redirect(back);
        }
        var fileName = Path.GetFileName(attachment.FileName.Replace('\\', '/')).Trim();
        if (string.IsNullOrEmpty(fileName) || fileName.Length > 255 || fileName.Any(char.IsControl) || name?.Trim().Length > 160)
        {
            TempData["Problem"] = "Shorten the file name or document title and try again.";
            return Redirect(back);
        }
        var title = string.IsNullOrWhiteSpace(name) ? fileName : name.Trim();
        var id = formId is not null && System.Text.RegularExpressions.Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Data.Ids.New();
        await using var tx = await Db.Database.BeginTransactionAsync();
        await Db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "Event" WHERE id = {Event.Id} FOR UPDATE""");

        if (!await Db.Documents.AnyAsync(d => d.Id == id))
        {
            using var content = new MemoryStream((int)attachment.Length);
            await attachment.CopyToAsync(content, HttpContext.RequestAborted);
            Db.Documents.Add(new() { Id = id, EventId = Event.Id, Name = title, Type = "Attachment" });
            Db.DocumentFiles.Add(new() { DocumentId = id, FileName = fileName, Data = content.ToArray() });
            Db.Activities.Add(new() { EventId = Event.Id, UserId = Me.Id, Action = "created", Entity = "Document", EntityId = id, Summary = $"Attached document {title}" });
            await Db.SaveChangesAsync();
            Flash("Document attached.");
        }
        await tx.CommitAsync();
        return Redirect(back + "#document-" + id);
    }

    public async Task<IActionResult> OnGetDownloadDocumentAsync(string documentId)
    {
        var eventId = await Db.Events.Where(e => e.Id == Id || e.Slug == Id).Select(e => e.Id).FirstOrDefaultAsync();
        if (eventId is null) return NotFound();
        if (!(await Access.ForEventAsync(Db, Me, eventId)).Sees("files")) return StatusCode(403);
        var file = await (from a in Db.DocumentFiles.AsNoTracking()
                          join d in Db.Documents.AsNoTracking() on a.DocumentId equals d.Id
                          where d.EventId == eventId && d.Id == documentId
                          select a).FirstOrDefaultAsync();
        if (file is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        return File(file.Data, "application/octet-stream", file.FileName);
    }

    public async Task<IActionResult> OnPostRemoveDocumentAsync(string documentId)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanPostNotes) return StatusCode(403);
        await using var tx = await Db.Database.BeginTransactionAsync();
        var query = Db.Documents.Where(d => d.EventId == Event.Id && d.Id == documentId);
        var name = await query.Select(d => d.Name).FirstOrDefaultAsync();
        if (name is not null && await query.ExecuteDeleteAsync() > 0)
        {
            Db.Activities.Add(new() { EventId = Event.Id, UserId = Me.Id, Action = "deleted", Entity = "Document", EntityId = documentId, Summary = $"Removed document {name}" });
            await Db.SaveChangesAsync();
            Flash("Document removed.");
        }
        await tx.CommitAsync();
        return Redirect($"/events/{Event.Id}?tab=files");
    }

    // ── Post-event: lessons learned and reviews (Node: routes/postevent.js) ──
    // Admins / event managers / owner, a custom grant with Post-event "edit", or (no grant) staff and finance
    public bool CanWritePost => Rights.Full || (Rights.Custom ? Rights.Edits("post") : Me.Role is Role.Staff or Role.Finance);

    private static string? Text(string? v) => string.IsNullOrWhiteSpace(v) ? null : (v.Trim().Length > 5000 ? v.Trim()[..5000] : v.Trim());

    public async Task<IActionResult> OnPostReportAsync(string? whatWentWell, string? whatToImprove)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanWritePost) return StatusCode(StatusCodes.Status403Forbidden);
        var report = await Db.Reports.FirstOrDefaultAsync(r => r.EventId == Event.Id);
        var (well, improve) = (Text(whatWentWell), Text(whatToImprove));
        if (report is null) Db.Reports.Add(report = new EventReport { EventId = Event.Id });
        else if (report.WhatWentWell == well && report.WhatToImprove == improve) { Flash("Nothing to change."); return Redirect($"/events/{Event.Id}?tab=post#lessons"); }
        report.WhatWentWell = well;
        report.WhatToImprove = improve;
        Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "EventReport", EntityId = report.Id, Summary = "Updated the lessons learned" });
        await Db.SaveChangesAsync();
        Flash("Lessons learned saved.");
        return Redirect($"/events/{Event.Id}?tab=post#lessons");
    }

    public async Task<IActionResult> OnPostReviewAsync(string? supplierId, string? venueId, int rating, string? comment)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanWritePost) return StatusCode(StatusCodes.Status403Forbidden);
        supplierId = string.IsNullOrEmpty(supplierId) ? null : supplierId;
        venueId = string.IsNullOrEmpty(venueId) ? null : venueId;
        string? problem = null;
        if ((supplierId is null) == (venueId is null)) problem = "Rate one supplier or the venue";
        else if (rating is < 1 or > 5) problem = "Pick 1 to 5 stars";
        var name = supplierId is not null ? await Db.Suppliers.Where(s => s.Id == supplierId).Select(s => s.Name).FirstOrDefaultAsync()
            : await Db.Venues.Where(v => v.Id == venueId).Select(v => v.Name).FirstOrDefaultAsync();
        if (problem is null && name is null) problem = "That supplier or venue no longer exists";
        if (problem is not null) { TempData["Problem"] = problem; return Redirect($"/events/{Event.Id}?tab=post#reviews"); }
        var review = await Db.Reviews.FirstOrDefaultAsync(r => r.EventId == Event.Id && (supplierId != null ? r.SupplierId == supplierId : r.VenueId == venueId));
        var text = Text(comment);
        if (review is not null && review.Rating == rating && review.Comment == text) { Flash("Nothing to change."); return Redirect($"/events/{Event.Id}?tab=post#reviews"); }
        if (review is null) Db.Reviews.Add(review = new Review { EventId = Event.Id, SupplierId = supplierId, VenueId = venueId });
        review.Rating = rating;
        review.Comment = text;
        review.UserId = Me.Id;
        Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "Review", EntityId = review.Id, Summary = $"Rated {name} {rating}/5" });
        try { await Db.SaveChangesAsync(); Flash($"Rated {name} {rating}/5."); }
        catch (DbUpdateException) { Flash($"{name} was just rated - check the rating."); }
        return Redirect($"/events/{Event.Id}?tab=post#reviews");
    }

    public async Task<IActionResult> OnPostReviewDeleteAsync(string reviewId)
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanWritePost) return StatusCode(StatusCodes.Status403Forbidden);
        var r = Event.Reviews.FirstOrDefault(x => x.Id == reviewId);
        if (r is not null && await Db.Reviews.Where(x => x.Id == reviewId).ExecuteDeleteAsync() > 0)
        {
            Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "deleted", Entity = "Review", EntityId = r.Id, Summary = $"Removed the review of {r.Supplier?.Name ?? r.Venue?.Name}" });
            await Db.SaveChangesAsync();
            Flash("Review removed.");
        }
        return Redirect($"/events/{Event.Id}?tab=post#reviews");
    }

    // Who to rate: the venue and every supplier used on the event, plus any already rated
    public List<(string Key, string? SupplierId, string? VenueId, string Name, string? Kind)> ReviewTargets()
    {
        var used = new Dictionary<string, (string, string?, string?, string, string?)>();
        if (Event.Venue is { } v) used[$"v:{v.Id}"] = ($"v:{v.Id}", null, v.Id, v.Name, "Venue");
        foreach (var c in Event.Catering.Where(c => c.Supplier is not null)) used[$"s:{c.SupplierId}"] = ($"s:{c.SupplierId}", c.SupplierId, null, c.Supplier!.Name, c.Supplier.Category);
        foreach (var b in Event.BudgetLines.Where(b => b.Supplier is not null)) used[$"s:{b.SupplierId}"] = ($"s:{b.SupplierId}", b.SupplierId, null, b.Supplier!.Name, b.Supplier.Category);
        foreach (var r in Event.Reviews)
        {
            var key = r.Venue is not null ? $"v:{r.VenueId}" : $"s:{r.SupplierId}";
            if (!used.ContainsKey(key)) used[key] = r.Venue is not null ? (key, null, r.VenueId, r.Venue.Name, "Venue") : (key, r.SupplierId, null, r.Supplier?.Name ?? "Supplier", r.Supplier?.Category);
        }
        return used.Values.ToList();
    }

    // ── Event materials: dispatch and check in (adding from the catalogue is its own page) ──
    public bool CanChangeMaterials => MaterialsService.MayChange(Me, Rights);

    public async Task<IActionResult> OnPostDispatchAsync()
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanChangeMaterials) return StatusCode(StatusCodes.Status403Forbidden);
        try { Flash($"Dispatched {await materials.DispatchAsync(Event.Id, Me)} lines."); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; }
        return Redirect($"/events/{Event.Id}?tab=kit&view=boxes");
    }

    public async Task<IActionResult> OnPostMaterialsCheckInAsync()
    {
        if (!await LoadAsync()) return NotFound();
        if (!CanChangeMaterials) return StatusCode(StatusCodes.Status403Forbidden);
        int N(string key) => int.TryParse(Request.Form[key].FirstOrDefault(), out var n) ? n : 0;
        var counts = Event.Kit.Where(k => MaterialBookings.Out.Contains(k.Status)).ToDictionary(k => k.Id,
            k => new MaterialsService.Count(N($"returned_{k.Id}"), N($"damaged_{k.Id}"), N($"missing_{k.Id}"), N($"leftover_{k.Id}"), Request.Form[$"note_{k.Id}"].FirstOrDefault()));
        try
        {
            var lost = await materials.CheckInAsync(Event.Id, counts, Me);
            Flash(lost > 0 ? $"Returns saved - {lost} damaged or missing." : "Returns saved - everything is back.");
        }
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect($"/events/{Event.Id}?tab=kit&view=boxes&checkin=1"); }
        return Redirect($"/events/{Event.Id}?tab=kit&view=boxes");
    }
}
