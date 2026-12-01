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
    public string? NewVenueCity { get; set; }
    public string? NewVenueCountry { get; set; }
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
            StartDate = Tz.DayKey(e.StartDate, e.Timezone), StartTime = Tz.Time(e.StartDate, e.Timezone),
            EndDate = Tz.DayKey(e.EndDate, e.Timezone), EndTime = Tz.Time(e.EndDate, e.Timezone),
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

    public sealed record BuiltTask(string Title, EventPhase Phase, string? Category, Priority Priority, int SortOrder, DateTime DueDate, string? Description);

    // Steps ≤ 0 count back from the start, > 0 forward from the end. Steps already in the past are due today
    // (midday UTC) and say when they were planned, so a late-created event starts with a clear list.
    public static (List<BuiltTask> Tasks, int LateCount) TasksFromTemplate(IEnumerable<ChecklistTemplateItem> items, DateTime start, DateTime end, DateTime now)
    {
        var today = now.Date;
        var late = 0;
        var tasks = items.OrderBy(i => i.SortOrder).Select((item, i) =>
        {
            var planned = (item.DaysFromStart <= 0 ? start : end).AddDays(item.DaysFromStart);
            var isLate = planned < today;
            if (isLate) late++;
            return new BuiltTask(item.Title, item.Phase, item.Category, item.Priority, i, isLate ? today.AddHours(12) : planned,
                isLate ? $"Planned for {planned.ToString("d MMM yyyy", GB)}; moved to today because the event was created after that date." : null);
        }).ToList();
        return (tasks, late);
    }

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
        if (f.Type is null) err["Type"] = "Pick an event type";
        f.BrandIds = f.BrandIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (f.BrandIds.Count == 0) err["BrandIds"] = "Pick at least one brand";
        else if (await db.Brands.CountAsync(b => f.BrandIds.Contains(b.Id)) != f.BrandIds.Count) err["BrandIds"] = "That brand no longer exists - reload the page";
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
                if (Text(f.NewVenueName) is null || Text(f.NewVenueCity) is null || Text(f.NewVenueCountry) is null) err["VenueId"] = "A new venue needs a name, city and country";
            }
            else if (string.IsNullOrEmpty(f.VenueId)) err["VenueId"] = "Pick a venue, add a new one, or mark the event as online";
            else if (!await db.Venues.AnyAsync(v => v.Id == f.VenueId)) err["VenueId"] = "That venue no longer exists";
        }
        if (!string.IsNullOrEmpty(f.OwnerId) && !await db.Users.AnyAsync(u => u.Id == f.OwnerId && u.Active)) err["OwnerId"] = "Pick someone on the team";

        var start = AtVenue(f.StartDate, f.StartTime, f.Timezone);
        var end = AtVenue(string.IsNullOrEmpty(f.EndDate) ? f.StartDate : f.EndDate, f.EndTime, f.Timezone);
        var setup = Day(f.SetupDate, "08:00");
        var ship = Day(f.ShipBy, "09:00");
        var back = Day(f.ReturnBy, "17:00");
        if (start is null || end is null) err["StartDate"] = "Pick a start and end date";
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
        Venue v;
        if (f.VenueId == EventInput.NewVenue)
        {
            v = new Venue { Name = Text(f.NewVenueName)!, City = Text(f.NewVenueCity)!, Country = Text(f.NewVenueCountry)!, Address = Text(f.NewVenueAddress) };
            db.Venues.Add(v);
        }
        else v = await db.Venues.FirstAsync(x => x.Id == f.VenueId);
        // City and country follow the venue unless the user typed their own
        return (v.Id, Text(f.City) ?? v.City, Text(f.Country) ?? v.Country);
    }

    private async Task<string> UniqueSlugAsync(string name, int year)
    {
        var b = Slugify(name.Contains(year.ToString()) ? name : $"{name} {year}");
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
        var lead = f.BrandIds.Contains(f.LeadBrandId ?? "") ? f.LeadBrandId! : f.BrandIds[0];
        var e = new Event
        {
            Name = f.Name, Type = f.Type!.Value, Status = f.StartAsIdea ? EventStatus.Idea : EventStatus.Planning,
            Slug = await UniqueSlugAsync(f.Name, start.Year), Description = Text(f.Description), Objectives = Text(f.Objectives),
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
        db.EventStaff.Add(new EventStaff
        {
            EventId = e.Id, UserId = ownerId, Name = owner.Name, Group = PersonGroup.Staff, BasedIn = owner.HomeCity, EventRole = "Event lead",
            Status = AttendanceStatus.Confirmed, Days = JsonMap(PlanCalculator.EventDays(e), "YES"), Dinner = YesNoTbc.Tbc,
            Stay = local ? StayType.OwnHome : StayType.Hotel, Nights = JsonMap(PlanCalculator.EventNights(e), local ? "NO" : "TBC"),
            TravelMode = local ? TravelMode.Local : TravelMode.Tbc, Rooms = local ? 0 : 1,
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

        var lead = f.BrandIds.Contains(f.LeadBrandId ?? "") ? f.LeadBrandId! : f.BrandIds[0];
        var before = string.Join(",", e.Brands.Select(b => $"{b.BrandId}:{b.IsLead}").Order());
        var after = string.Join(",", f.BrandIds.Select(id => $"{id}:{id == lead}").Order());
        if (before != after)
        {
            db.EventBrands.RemoveRange(e.Brands);
            foreach (var id in f.BrandIds) db.EventBrands.Add(new EventBrand { EventId = e.Id, BrandId = id, IsLead = id == lead });
            changed.Add("brands");
        }
        if (changed.Count > 0) Log(me, e.Id, "updated", "Event", e.Id, $"Updated {string.Join(", ", changed)}");

        // Moving the start moves open task dates with it (unless the user said not to)
        var shiftDays = changed.Contains("dates") && f.ShiftTasks ? (int)Math.Round((start - db.Entry(e).Property(x => x.StartDate).OriginalValue).TotalDays, MidpointRounding.AwayFromZero) : 0;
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
}
