using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

// What the event form sends (create and edit). Dates are the venue's calendar; times are the venue's clock.
public class EventInput
{
    public string Name { get; set; } = "";
    public EventType? Type { get; set; }
    public List<string> BrandIds { get; set; } = [];
    public string? LeadBrandId { get; set; }
    public string? Description { get; set; }
    public string? Objectives { get; set; }
    public bool IsVirtual { get; set; }
    public string? VenueId { get; set; } // "" none, an id, or NewVenue
    public string? NewVenueName { get; set; }
    public string? NewVenueCity { get; set; }    // empty = City (the form has one City / Country pair)
    public string? NewVenueCountry { get; set; } // empty = Country
    public string? NewVenueAddress { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string Timezone { get; set; } = "Europe/London";
    public string? StartDate { get; set; }
    public string StartTime { get; set; } = "09:00";
    public string? EndDate { get; set; }
    public string EndTime { get; set; } = "17:00";
    public string? SetupDate { get; set; }
    public string? ShipBy { get; set; }
    public string? ReturnBy { get; set; }
    public string? OwnerId { get; set; }
    public string? TemplateId { get; set; } = EventWriter.AutoChecklist; // "auto" = the type's checklist, empty = none
    public string Currency { get; set; } = "GBP";
    public decimal? BudgetTotal { get; set; }
    public decimal? TargetRevenue { get; set; }
    public int? ExpectedAttendees { get; set; }
    public string? CoverColour { get; set; }
    public bool ShiftTasks { get; set; } = true; // edit: move open task dates with the event
    public bool StartAsIdea { get; set; }
    public Dictionary<string, string> Access { get; set; } = []; // create: userId → access preset key ("" = usual rights)

    public const string NewVenue = "__new";

    public static EventInput From(Event e)
    {
        var lead = e.Brands.FirstOrDefault(b => b.IsLead)?.BrandId ?? e.Brands.FirstOrDefault()?.BrandId;
        return new EventInput
        {
            Name = e.Name, Type = e.Type, BrandIds = e.Brands.Select(b => b.BrandId).ToList(), LeadBrandId = lead,
            Description = e.Description, Objectives = e.Objectives, IsVirtual = e.IsVirtual, VenueId = e.VenueId ?? "",
            City = e.City, Country = e.Country, Timezone = e.Timezone,
            StartDate = e.DatesTbc ? null : Tz.DayKey(e.StartDate, e.Timezone), StartTime = e.DatesTbc ? "09:00" : Tz.Time(e.StartDate, e.Timezone),
            EndDate = e.DatesTbc ? null : Tz.DayKey(e.EndDate, e.Timezone), EndTime = e.DatesTbc ? "17:00" : Tz.Time(e.EndDate, e.Timezone),
            // Date-only fields are calendar days: their UTC date is the day meant
            SetupDate = e.SetupDate?.ToString("yyyy-MM-dd"), ShipBy = e.ShipBy?.ToString("yyyy-MM-dd"), ReturnBy = e.ReturnBy?.ToString("yyyy-MM-dd"),
            OwnerId = e.OwnerId, Currency = e.Currency, BudgetTotal = e.BudgetTotal, TargetRevenue = e.TargetRevenue,
            ExpectedAttendees = e.ExpectedAttendees, CoverColour = e.CoverColour,
        };
    }
}

public sealed record SaveResult(Event? Event, Dictionary<string, string> Errors, int TaskCount = 0, int LateCount = 0)
{
    public bool Ok => Errors.Count == 0 && Event is not null;
}

public class EventWriter(AppDb db)
{
    public const string AutoChecklist = "auto";
    private static readonly CultureInfo GB = CultureInfo.GetCultureInfo("en-GB");

    // ── Rules shared with the Node app (server/routes/events.js, server/lib/checklist.js) ──

    public static string Slugify(string s)
    {
        var plain = new string(s.ToLowerInvariant().Normalize(NormalizationForm.FormKD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        var slug = Regex.Replace(plain, "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 60) slug = slug[..60];
        return slug.Length == 0 ? "event" : slug;
    }

    public sealed record BuiltTask(string Title, EventPhase Phase, string? Category, Priority Priority, int SortOrder, DateTime? DueDate, string? Description);

    // Steps ≤ 0 count back from the start, > 0 forward from the end. Steps already in the past are due today
    // (midday UTC) and say when they were planned, so a late-created event starts with a clear list.
    // An event without dates: the tasks wait, each remembering when it falls (WaitingNote), and are dated with the event.
    public static (List<BuiltTask> Tasks, int LateCount) TasksFromTemplate(IEnumerable<ChecklistTemplateItem> items, DateTime start, DateTime end, DateTime now)
    {
        var undated = Event.IsTbcDay(start);
        var late = 0;
        var tasks = items.OrderBy(i => i.SortOrder).Select((item, i) =>
        {
            var fromEnd = item.DaysFromStart > 0;
            if (undated) return new BuiltTask(item.Title, item.Phase, item.Category, item.Priority, i, null, WaitingNote(fromEnd, item.DaysFromStart, null));
            var (due, note) = DueBy((fromEnd ? end : start).AddDays(item.DaysFromStart), now, "the event was created after that date");
            if (note is not null) late++;
            return new BuiltTask(item.Title, item.Phase, item.Category, item.Priority, i, due, note);
        }).ToList();
        return (tasks, late);
    }

    // A planned day already in the past → due today (midday UTC), with a note saying when it was planned
    private static (DateTime Due, string? Note) DueBy(DateTime planned, DateTime now, string why) =>
        planned < now.Date ? (now.Date.AddHours(12), $"Planned for {planned.ToString("d MMM yyyy", GB)}; moved to today because {why}.") : (planned, null);

    // ── Tasks waiting for the event's dates ──
    // The note says in plain words when the task falls, and is read back when the event gets its dates
    // (so a renamed task, or one from any checklist, still gets the right day). The task's own text follows it.
    public const string WaitingPrefix = "Gets its due date when the event's dates are decided";
    private static readonly Regex WaitingRx = new(@"^Gets its due date when the event's dates are decided \((?:on the (?<a0>start|end) day|(?<n>\d+) days? (?<dir>before|after) the (?<a>start|end))\)\.(?:\r?\n\r?\n(?<rest>[\s\S]*))?$");
    private static readonly Regex LateRx = new(@"^Planned for [^;]+; moved to today because [^.]*\.(?:\r?\n\r?\n)?");

    public static string WaitingNote(bool fromEnd, int days, string? rest)
    {
        var anchor = fromEnd ? "end" : "start";
        var n = Math.Abs(days);
        var when = days == 0 ? $"on the {anchor} day" : $"{n} day{(n == 1 ? "" : "s")} {(days < 0 ? "before" : "after")} the {anchor}";
        return $"{WaitingPrefix} ({when}).{(string.IsNullOrWhiteSpace(rest) ? "" : "\n\n" + rest)}";
    }

    public static (bool FromEnd, int Days, string? Text)? ParseWaiting(string? note)
    {
        var m = WaitingRx.Match(note ?? "");
        if (!m.Success) return null;
        var rest = m.Groups["rest"].Success && m.Groups["rest"].Value.Trim().Length > 0 ? m.Groups["rest"].Value : null;
        if (m.Groups["a0"].Success) return (m.Groups["a0"].Value == "end", 0, rest);
        var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        return (m.Groups["a"].Value == "end", m.Groups["dir"].Value == "before" ? -n : n, rest);
    }

    private static string? Join(string? a, string? b) => a is null ? b : b is null ? a : $"{a}\n\n{b}";

    private static DateTime? Day(string? s, string time) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? DateTime.SpecifyKind(d.Add(TimeSpan.Parse(time, CultureInfo.InvariantCulture)), DateTimeKind.Utc) : null;

    private static DateTime? AtVenue(string? day, string? time, string zone)
    {
        if (!DateTime.TryParseExact($"{day}T{(string.IsNullOrWhiteSpace(time) ? "00:00" : time)}", "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
        return Tz.ToUtc(local, zone);
    }

    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // Validate and turn the form into values. Same messages as the Node app.
    private async Task<(Dictionary<string, string> Errors, DateTime Start, DateTime End, DateTime? Setup, DateTime? Ship, DateTime? Return)> CheckAsync(EventInput f)
    {
        var err = new Dictionary<string, string>();
        f.Name = f.Name?.Trim() ?? "";
        if (f.Name.Length == 0) err["Name"] = "Give the event a name";
        // Only the name is needed: everything else can be decided later (type defaults to Conference)
        f.Type ??= EventType.Conference;
        f.BrandIds = f.BrandIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (f.BrandIds.Count > 0 && await db.Brands.CountAsync(b => f.BrandIds.Contains(b.Id)) != f.BrandIds.Count) err["BrandIds"] = "That brand no longer exists - reload the page";
        if (!Tz.Known(f.Timezone)) err["Timezone"] = "Pick a time zone";
        if (!Regex.IsMatch(f.Currency ?? "", "^[A-Z]{3}$")) err["Currency"] = "Pick a currency";
        if (f.CoverColour is { Length: > 0 } c && !Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$")) err["CoverColour"] = "Pick a card colour";
        if (f.BudgetTotal < 0) err["BudgetTotal"] = "Budget must be an amount of 0 or more";
        if (f.TargetRevenue < 0) err["TargetRevenue"] = "Target revenue must be an amount of 0 or more";
        if (f.ExpectedAttendees < 0) err["ExpectedAttendees"] = "Expected attendees must be a whole number of 0 or more";
        if (!f.IsVirtual)
        {
            if (f.VenueId == EventInput.NewVenue)
            {
                // The new venue's city and country are the event's City / Country fields (one pair on the form)
                if (Text(f.NewVenueName) is null) err["NewVenueName"] = "Give the new venue a name";
                if ((Text(f.NewVenueCity) ?? Text(f.City)) is null) err["City"] = "Add the new venue's city";
                if ((Text(f.NewVenueCountry) ?? Text(f.Country)) is null) err["Country"] = "Add the new venue's country";
            }
            else if (!string.IsNullOrEmpty(f.VenueId) && !await db.Venues.AnyAsync(v => v.Id == f.VenueId)) err["VenueId"] = "That venue no longer exists";
        }
        if (!string.IsNullOrEmpty(f.OwnerId) && !await db.Users.AnyAsync(u => u.Id == f.OwnerId && u.Active)) err["OwnerId"] = "Pick someone on the team";

        var setup = Day(f.SetupDate, "08:00");
        var ship = Day(f.ShipBy, "09:00");
        var back = Day(f.ReturnBy, "17:00");
        // No dates yet: the event is stored as "Dates to be decided" (Event.DatesTbcDay)
        if (string.IsNullOrWhiteSpace(f.StartDate) && string.IsNullOrWhiteSpace(f.EndDate))
        {
            if (ship is not null && back is not null && back < ship) err["ReturnBy"] = "Materials can't be back before they leave";
            return (err, Event.DatesTbcDay, Event.DatesTbcDay, setup, ship, back);
        }
        var start = AtVenue(f.StartDate, f.StartTime, f.Timezone);
        var end = AtVenue(string.IsNullOrEmpty(f.EndDate) ? f.StartDate : f.EndDate, f.EndTime, f.Timezone);
        if (string.IsNullOrWhiteSpace(f.StartDate)) err["StartDate"] = "Add the start date too, or leave both dates empty";
        else if (start is null || end is null) err["StartDate"] = "Pick a start and end date";
        else
        {
            if (end < start) err["EndDate"] = "The event ends before it starts - check the dates";
            if (setup is not null && setup > start) err["SetupDate"] = "Setup day must be on or before the start date";
            if (ship is not null && ship > start) err["ShipBy"] = "Materials must leave on or before the start date";
            if (back is not null && back < end) err["ReturnBy"] = "Materials can't be back before the event ends";
        }
        return (err, start ?? default, end ?? default, setup, ship, back);
    }

    private async Task<(string? VenueId, string? City, string? Country)> VenueAsync(EventInput f)
    {
        if (f.IsVirtual) return (null, Text(f.City) ?? "Online", Text(f.Country));
        if (string.IsNullOrEmpty(f.VenueId)) return (null, Text(f.City), Text(f.Country)); // venue to be decided
        Venue v;
        if (f.VenueId == EventInput.NewVenue)
        {
            v = new Venue { Name = Text(f.NewVenueName)!, City = (Text(f.NewVenueCity) ?? Text(f.City))!, Country = (Text(f.NewVenueCountry) ?? Text(f.Country))!, Address = Text(f.NewVenueAddress) };
            db.Venues.Add(v);
        }
        else v = await db.Venues.FirstAsync(x => x.Id == f.VenueId);
        // City and country follow the venue unless the user typed their own
        return (v.Id, Text(f.City) ?? v.City, Text(f.Country) ?? v.Country);
    }

    private async Task<string> UniqueSlugAsync(string name, int? year)
    {
        var b = Slugify(year is null || name.Contains(year.ToString()!) ? name : $"{name} {year}");
        var slug = b;
        for (var n = 2; await db.Events.AnyAsync(e => e.Slug == slug); n++) slug = $"{b}-{n}";
        return slug;
    }

    private static string JsonMap(IEnumerable<string> keys, string value) => JsonSerializer.Serialize(keys.ToDictionary(k => k, _ => value));

    private void Log(CurrentUser me, string eventId, string action, string entity, string? entityId, string summary) =>
        db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = action, Entity = entity, EntityId = entityId, Summary = summary });

    // ── Create ──
    public async Task<SaveResult> CreateAsync(EventInput f, CurrentUser me, DateTime now)
    {
        var (err, start, end, setup, ship, back) = await CheckAsync(f);
        if (err.Count > 0) return new(null, err);
        // Every new event starts with the starting tasks: the checklist for its type, else the default one ("" = none)
        f.TemplateId ??= "";
        ChecklistTemplate? template = f.TemplateId switch
        {
            "" => null,
            AutoChecklist => await db.ChecklistTemplates.Include(t => t.Items).FirstOrDefaultAsync(t => t.EventType == f.Type)
                ?? await db.ChecklistTemplates.Include(t => t.Items).FirstOrDefaultAsync(t => t.EventType == null),
            _ => await db.ChecklistTemplates.Include(t => t.Items).FirstOrDefaultAsync(t => t.Id == f.TemplateId),
        };
        if (f.TemplateId is not ("" or AutoChecklist) && template is null) return new(null, new() { ["TemplateId"] = "That checklist no longer exists" });

        await using var tx = await db.Database.BeginTransactionAsync();
        var (venueId, city, country) = await VenueAsync(f);
        var ownerId = string.IsNullOrEmpty(f.OwnerId) ? me.Id : f.OwnerId;
        var owner = await db.Users.FirstAsync(u => u.Id == ownerId);
        var lead = f.BrandIds.Contains(f.LeadBrandId ?? "") ? f.LeadBrandId! : f.BrandIds.FirstOrDefault();
        var e = new Event
        {
            Name = f.Name, Type = f.Type!.Value, Status = f.StartAsIdea ? EventStatus.Idea : EventStatus.Planning,
            Slug = await UniqueSlugAsync(f.Name, Event.IsTbcDay(start) ? null : start.Year), Description = Text(f.Description), Objectives = Text(f.Objectives),
            StartDate = start, EndDate = end, SetupDate = setup, ShipBy = ship, ReturnBy = back, Timezone = f.Timezone,
            IsVirtual = f.IsVirtual, VenueId = venueId, City = city, Country = country, Currency = f.Currency,
            BudgetTotal = f.BudgetTotal, TargetRevenue = f.TargetRevenue, ExpectedAttendees = f.ExpectedAttendees,
            CoverColour = Text(f.CoverColour)?.ToLowerInvariant(), OwnerId = ownerId,
            Brands = f.BrandIds.Select(id => new EventBrand { BrandId = id, IsLead = id == lead }).ToList(),
        };
        db.Events.Add(e);
        Log(me, e.Id, "created", "Event", e.Id, $"Created event \"{e.Name}\"");

        // The owner leads the event, so they're on the guest list from day one: every day, and every night if they travel
        var local = e.IsVirtual || (!string.IsNullOrEmpty(owner.HomeCity) && owner.HomeCity == e.City);
        // Nowhere to go yet (no venue or city): where they sleep and how they travel wait too
        var unknown = !e.IsVirtual && string.IsNullOrEmpty(e.City);
        db.EventStaff.Add(new EventStaff
        {
            EventId = e.Id, UserId = ownerId, Name = owner.Name, Group = PersonGroup.Staff, BasedIn = owner.HomeCity, EventRole = "Event lead",
            Status = AttendanceStatus.Confirmed, Days = e.DatesTbc ? "{}" : JsonMap(PlanCalculator.EventDays(e), "YES"), Dinner = YesNoTbc.Tbc,
            Stay = unknown ? null : local ? StayType.OwnHome : StayType.Hotel, Nights = e.DatesTbc ? "{}" : JsonMap(PlanCalculator.EventNights(e), local ? "NO" : "TBC"),
            TravelMode = unknown ? null : local ? TravelMode.Local : TravelMode.Tbc, Rooms = local || unknown ? 0 : 1,
        });

        // Other people the admin set up on the event, with what they may see and change (never the owner: they lead it)
        var picked = f.Access.Where(a => a.Key != ownerId && AccessPresets.Find(a.Value) is not null).ToList();
        if (picked.Count > 0)
        {
            var ids = picked.Select(a => a.Key).ToList();
            var allowed = await db.Users.Where(u => ids.Contains(u.Id) && AccessPresets.NeedsAccess.Contains(u.Role)).Select(u => u.Id).ToListAsync();
            foreach (var (userId, key) in picked.Where(a => allowed.Contains(a.Key)))
            {
                var p = AccessPresets.Find(key)!;
                db.EventAccess.Add(new EventAccess
                {
                    EventId = e.Id, UserId = userId, Areas = AccessPresets.ToJson(p.Areas),
                    CanEditEvent = p.CanEditEvent, CanChangeStatus = p.CanChangeStatus, CanManageAccess = p.CanManageAccess,
                });
            }
        }

        int taskCount = 0, lateCount = 0;
        if (template is not null)
        {
            var (tasks, late) = TasksFromTemplate(template.Items, start, end, now);
            foreach (var t in tasks)
            {
                var task = new EventTask { EventId = e.Id, Title = t.Title, Phase = t.Phase, Category = t.Category, Priority = t.Priority, SortOrder = t.SortOrder, DueDate = t.DueDate, Description = t.Description };
                task.Owners.Add(new TaskOwner { TaskId = task.Id, UserId = ownerId });
                db.Tasks.Add(task);
            }
            (taskCount, lateCount) = (tasks.Count, late);
            Log(me, e.Id, "created", "Task", null, $"Added {taskCount} tasks from \"{template.Name}\"{(late > 0 ? $" ({late} already late, due today)" : "")}");
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(e, [], taskCount, lateCount);
    }

    // The event just got its dates: every open task waiting for them gets its due date from its note
    private async Task DateWaitingTasksAsync(Event e, CurrentUser me, DateTime now)
    {
        var waiting = await db.Tasks.Where(t => t.EventId == e.Id && t.DueDate == null && t.Status != Data.TaskStatus.Done
            && t.Description != null && t.Description.StartsWith(WaitingPrefix)).ToListAsync();
        var n = 0;
        foreach (var task in waiting)
        {
            if (ParseWaiting(task.Description) is not { } w) continue;
            var (due, note) = DueBy((w.FromEnd ? e.EndDate : e.StartDate).AddDays(w.Days), now, "the event got its dates after that date");
            task.DueDate = due;
            task.Description = Join(note, w.Text);
            n++;
        }
        if (n > 0) Log(me, e.Id, "updated", "Task", null, $"Gave {n} waiting tasks their due dates from the event's new dates");
    }

    // The event's dates were taken away: open tasks wait for the new dates, each keeping how far it was from the start
    private async Task ParkTasksAsync(Event e, DateTime oldStart, CurrentUser me)
    {
        var open = await db.Tasks.Where(t => t.EventId == e.Id && t.Status != Data.TaskStatus.Done && t.DueDate != null).ToListAsync();
        foreach (var t in open)
        {
            var rest = t.Description is null ? null : LateRx.Replace(t.Description, "");
            t.Description = WaitingNote(false, (t.DueDate!.Value.Date - oldStart.Date).Days, string.IsNullOrWhiteSpace(rest) ? null : rest);
            t.DueDate = null;
        }
        if (open.Count > 0) Log(me, e.Id, "updated", "Task", null, $"{open.Count} open tasks wait for the event's new dates");
    }

    // The event lead's guest-list row from an event created without dates or a place: fill what was left empty
    // (days, nights, where they stay, how they travel) once the event has them. Anything already set is kept.
    private async Task FillLeadAsync(Event e)
    {
        if (e.OwnerId is null) return;
        var row = await db.EventStaff.FirstOrDefaultAsync(s => s.EventId == e.Id && s.UserId == e.OwnerId);
        if (row is null) return;
        var owner = await db.Users.AsNoTracking().FirstAsync(u => u.Id == e.OwnerId);
        var known = e.IsVirtual || !string.IsNullOrEmpty(e.City);
        var local = e.IsVirtual || (!string.IsNullOrEmpty(owner.HomeCity) && owner.HomeCity == e.City);
        static bool Empty(string? json) => string.IsNullOrWhiteSpace(json) || json.Trim() == "{}";
        if (known && row.Stay is null)
        {
            row.Stay = local ? StayType.OwnHome : StayType.Hotel;
            row.TravelMode ??= local ? TravelMode.Local : TravelMode.Tbc;
            row.Rooms = local ? 0 : 1;
        }
        if (e.DatesTbc) return;
        if (Empty(row.Days)) row.Days = JsonMap(PlanCalculator.EventDays(e), "YES");
        if (row.Stay is not null && Empty(row.Nights)) row.Nights = JsonMap(PlanCalculator.EventNights(e), row.Stay == StayType.OwnHome ? "NO" : "TBC");
    }

    // ── Edit ──
    public async Task<SaveResult> UpdateAsync(string eventId, EventInput f, CurrentUser me)
    {
        var e = await db.Events.Include(x => x.Brands).FirstOrDefaultAsync(x => x.Id == eventId);
        if (e is null) return new(null, new() { [""] = "Event not found" });
        var (err, start, end, setup, ship, back) = await CheckAsync(f);
        if (err.Count > 0) return new(null, err);

        // Stock bookings follow the event's dates: moving them is refused when it leaves another event short (MaterialBookings)
        var datesMove = start != e.StartDate || end != e.EndDate || ship != e.ShipBy || back != e.ReturnBy;
        var booked = datesMove ? await db.Kit.Where(k => k.EventId == e.Id && k.CatalogueItemId != null).Select(k => k.CatalogueItemId).Distinct().ToListAsync() : [];

        await using var tx = await db.Database.BeginTransactionAsync();
        try { await MaterialBookings.ProtectAsync(db, me, booked, e.Id, false, Save); }
        catch (UserError ex) { return new(null, new() { ["StartDate"] = ex.Message }); }
        await tx.CommitAsync();
        return new(e, []);

        async Task Save()
        {
        var (venueId, city, country) = await VenueAsync(f);
        var changed = new List<string>();
        void Set<T>(string label, T before, T after, Action<T> apply)
        {
            if (EqualityComparer<T>.Default.Equals(before, after)) return;
            apply(after);
            if (!changed.Contains(label)) changed.Add(label);
        }
        Set("name", e.Name, f.Name, v => e.Name = v);
        Set("type", e.Type, f.Type!.Value, v => e.Type = v);
        Set("description", e.Description, Text(f.Description), v => e.Description = v);
        Set("objectives", e.Objectives, Text(f.Objectives), v => e.Objectives = v);
        Set("dates", e.StartDate, start, v => e.StartDate = v);
        Set("dates", e.EndDate, end, v => e.EndDate = v);
        Set("setup day", e.SetupDate, setup, v => e.SetupDate = v);
        Set("materials dates", e.ShipBy, ship, v => e.ShipBy = v);
        Set("materials dates", e.ReturnBy, back, v => e.ReturnBy = v);
        Set("time zone", e.Timezone, f.Timezone, v => e.Timezone = v);
        Set("online / in person", e.IsVirtual, f.IsVirtual, v => e.IsVirtual = v);
        Set("venue", e.VenueId, venueId, v => e.VenueId = v);
        Set("city", e.City, city, v => e.City = v);
        Set("country", e.Country, country, v => e.Country = v);
        Set("currency", e.Currency, f.Currency, v => e.Currency = v);
        Set("budget", e.BudgetTotal, f.BudgetTotal, v => e.BudgetTotal = v);
        Set("target revenue", e.TargetRevenue, f.TargetRevenue, v => e.TargetRevenue = v);
        Set("expected attendees", e.ExpectedAttendees, f.ExpectedAttendees, v => e.ExpectedAttendees = v);
        Set("card colour", e.CoverColour, Text(f.CoverColour)?.ToLowerInvariant(), v => e.CoverColour = v);
        if (!string.IsNullOrEmpty(f.OwnerId)) Set("owner", e.OwnerId, f.OwnerId, v => e.OwnerId = v);

        var lead = f.BrandIds.Contains(f.LeadBrandId ?? "") ? f.LeadBrandId! : f.BrandIds.FirstOrDefault();
        var before = string.Join(",", e.Brands.Select(b => $"{b.BrandId}:{b.IsLead}").Order());
        var after = string.Join(",", f.BrandIds.Select(id => $"{id}:{id == lead}").Order());
        if (before != after)
        {
            db.EventBrands.RemoveRange(e.Brands);
            foreach (var id in f.BrandIds) db.EventBrands.Add(new EventBrand { EventId = e.Id, BrandId = id, IsLead = id == lead });
            changed.Add("brands");
        }
        if (changed.Count > 0) Log(me, e.Id, "updated", "Event", e.Id, $"Updated {string.Join(", ", changed)}");

        // Moving the start moves open task dates with it (unless the user said not to). Not when the event gets its
        // first dates or goes back to "to be decided": then waiting starting tasks get their dates instead.
        var oldStart = db.Entry(e).Property(x => x.StartDate).OriginalValue;
        var wasTbc = Event.IsTbcDay(oldStart);
        var shiftDays = changed.Contains("dates") && f.ShiftTasks && !wasTbc && !e.DatesTbc ? (int)Math.Round((start - oldStart).TotalDays, MidpointRounding.AwayFromZero) : 0;
        await db.SaveChangesAsync();
        if (wasTbc && !e.DatesTbc) await DateWaitingTasksAsync(e, me, DateTime.UtcNow);
        if (!wasTbc && e.DatesTbc) await ParkTasksAsync(e, oldStart, me);
        await FillLeadAsync(e);
        await db.SaveChangesAsync();
        if (shiftDays != 0)
        {
            var moved = await db.Tasks.Where(t => t.EventId == e.Id && t.Status != Data.TaskStatus.Done && t.DueDate != null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.DueDate, t => t.DueDate!.Value.AddDays(shiftDays)));
            if (moved > 0)
            {
                Log(me, e.Id, "updated", "Task", null, $"Moved {moved} open task dates by {(shiftDays > 0 ? "+" : "")}{shiftDays} days with the event");
                await db.SaveChangesAsync();
            }
        }
        }
    }

    // ── Status ──
    public async Task<string?> ChangeStatusAsync(string eventId, EventStatus to, CurrentUser me)
    {
        var e = await db.Events.FirstOrDefaultAsync(x => x.Id == eventId);
        if (e is null) return "Event not found";
        if (e.Status == to) return null;
        var from = e.Status;
        // A cancelled or closed event releases its planned materials; reopening it books them again (stock check)
        var booked = await db.Kit.Where(k => k.EventId == e.Id && k.CatalogueItemId != null).Select(k => k.CatalogueItemId).Distinct().ToListAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var n = 0;
        try
        {
            await MaterialBookings.ProtectAsync(db, me, booked, e.Id, false, async () =>
            {
                // Conditional: two people changing it at once → one change, one activity row
                n = await db.Events.Where(x => x.Id == eventId && x.Status == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, to).SetProperty(x => x.UpdatedAt, DateTime.UtcNow));
                if (n > 0)
                {
                    Log(me, e.Id, "status", "Event", e.Id, $"Status changed: {Fmt.Label(from)} → {Fmt.Label(to)}");
                    await db.SaveChangesAsync();
                }
            });
        }
        catch (UserError ex) { return ex.Message; }
        if (n > 0) await tx.CommitAsync();
        return null;
    }

    // ── Delete ──
    // What deleting an event would remove, and why it can't be deleted (null = it can). Once boxes or materials have gone
    // out to an event it can only be cancelled, so they stay tracked until they're back.
    public sealed record DeleteCheck(string? Blocked, int Delegates, int Paid, int Tasks, int Team, int Sessions, int Materials, int CostLines, int Files);

    public async Task<DeleteCheck> CheckDeleteAsync(string eventId)
    {
        string? blocked = null;
        if (await db.Kit.AnyAsync(k => k.EventId == eventId && MaterialsService.SentStates.Contains(k.Status))
            || await db.AssetMovements.AnyAsync(m => m.EventId == eventId && m.Status != MovementStatus.Planned)
            || await db.Shipments.AnyAsync(s => s.EventId == eventId && s.Status != ShipmentStatus.Draft))
            blocked = "Boxes or materials have already been sent to this event, so it can't be deleted. Cancel it instead: everything stays tracked until it's back.";
        return new(blocked,
            await db.Attendees.CountAsync(a => a.EventId == eventId),
            await db.Attendees.CountAsync(a => a.EventId == eventId && a.Payment == PaymentStatus.Paid),
            await db.Tasks.CountAsync(t => t.EventId == eventId),
            await db.EventStaff.CountAsync(p => p.EventId == eventId),
            await db.Sessions.CountAsync(x => x.EventId == eventId),
            await db.Kit.CountAsync(k => k.EventId == eventId),
            await db.BudgetLines.CountAsync(b => b.EventId == eventId),
            await db.Documents.CountAsync(d => d.EventId == eventId));
    }

    // Deletes the event and everything planned for it (the database removes its records with it). typedName must be
    // the event's name, as a last check. Returns why it was refused, or null when it's gone.
    public async Task<string?> DeleteAsync(string eventId, string? typedName, CurrentUser me)
    {
        if (!Access.CanManageEvents(me.Role)) return "Only admins and event managers can delete an event";
        var e = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId);
        if (e is null) return "Event not found";
        if (!string.Equals((typedName ?? "").Trim(), e.Name.Trim(), StringComparison.OrdinalIgnoreCase)) return $"Type the event's name exactly to delete it: {e.Name}";
        await using var tx = await db.Database.BeginTransactionAsync();
        var check = await CheckDeleteAsync(eventId);
        if (check.Blocked is not null) return check.Blocked;
        // Boxes only planned for it go back to the store; waybills never sent go with it
        await db.Shipments.Where(x => x.EventId == eventId && x.Status == ShipmentStatus.Draft).ExecuteDeleteAsync();
        await db.AssetMovements.Where(m => m.EventId == eventId && m.Status == MovementStatus.Planned).ExecuteDeleteAsync();
        await db.Assets.Where(a => a.EventId == eventId && a.Status == AssetStatus.Reserved).ExecuteUpdateAsync(x => x.SetProperty(a => a.Status, AssetStatus.InStorage));
        // Its guides and offer sheets live in their own schemas, without a link the database follows
        await db.EventGuides.Where(g => g.EventId == eventId).ExecuteDeleteAsync();
        await db.OfferSheets.Where(o => o.EventId == eventId).ExecuteDeleteAsync();
        var n = await db.Events.Where(x => x.Id == eventId).ExecuteDeleteAsync();
        if (n == 0) return "Event not found";
        // Kept after the event's own activity has gone with it
        db.Activities.Add(new Activity { UserId = me.Id, Action = "deleted", Entity = "Event", EntityId = eventId, Summary = $"Deleted the event {e.Name} ({(e.DatesTbc ? "dates TBC" : Fmt.Range(e.StartDate, e.EndDate))}): {check.Delegates} delegates, {check.Tasks} tasks, {check.Team} people, {check.Materials} materials" });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return null;
    }
}
