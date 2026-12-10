using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Security;

// Per-event access: what one person may see or change on one event (same rules as the Node app's
// server/lib/access.js). Admins and event managers can do everything everywhere; an event's owner has full
// access to it (unless they are a viewer). Anyone else gets their role's usual rights, unless an admin has set
// them up on the event (EventAccess): then each area (one per tab) is hidden, view-only or editable.
// Always decided here on the server - pages leave out what is hidden rather than hiding it in the browser.
public enum Level { Hidden, View, Edit }

public sealed record EventRights(bool Full, bool Custom, IReadOnlyDictionary<string, Level> Areas, bool Money,
    bool CanEditEvent, bool CanChangeStatus, bool CanManageAccess)
{
    // Areas this person may edit only because they own an open task there (see Access.TaskTab)
    public IReadOnlyCollection<string> FromTasks { get; init; } = [];

    public bool Sees(string area) => Areas.TryGetValue(area, out var l) && l != Level.Hidden;
    public bool Edits(string area) => Areas.TryGetValue(area, out var l) && l == Level.Edit;
}

public static class Access
{
    public static readonly Role[] FullRoles = [Role.Admin, Role.EventManager];

    // One area per event tab (Overview is always visible). "budget" also covers every cost and revenue figure.
    public static readonly (string Key, string Label)[] Areas =
    [
        ("tasks", "Tasks"), ("venue", "Venue"), ("staff", "Staff"), ("agenda", "Agenda & speakers"), ("food", "Food"),
        ("kit", "Event materials"), ("budget", "Budget & revenue"), ("attendees", "Attendees"),
        ("sales", "Pricing & orders"), ("post", "Post-event"), ("files", "Files & notes"),
    ];

    // Which area each kind of record belongs to (records.js paths)
    private static readonly Dictionary<string, string> AreaOfPath = new()
    {
        ["staff"] = "staff", ["travel-legs"] = "staff", ["hotels"] = "staff", ["catering"] = "food", ["budget-lines"] = "budget", ["sessions"] = "agenda",
        ["kit"] = "kit", ["stock-lines"] = "kit", ["attendees"] = "attendees", ["offers"] = "sales", ["exhibitors"] = "sales", ["tasks"] = "tasks",
        ["leads"] = "post",
    };
    public static string AreaOf(string path) => AreaOfPath[path];
    public static string AreaLabel(string area) => Areas.First(a => a.Key == area).Label;

    private static Dictionary<string, Level> All(Level l) => Areas.ToDictionary(a => a.Key, _ => l);

    // Unknown areas dropped, missing ones view-only. Venue got its own tab on 10 Dec 2026: set-ups saved before then
    // have no "venue", so it follows Staff (the logistics) and "Tasks only" stays hidden, "Logistics" stays editable.
    public static Dictionary<string, Level> CleanAreas(string? json)
    {
        var areas = All(Level.View);
        if (string.IsNullOrWhiteSpace(json)) return areas;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return areas;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (areas.ContainsKey(p.Name) && p.Value.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<Level>(p.Value.GetString(), ignoreCase: true, out var l)) areas[p.Name] = l;
            if (!doc.RootElement.TryGetProperty("venue", out _)) areas["venue"] = areas["staff"];
        }
        catch (JsonException) { }
        return areas;
    }

    // taskAreas: the Area of each open task this person owns on the event. Each one that matches a tab lets them
    // edit that tab until the task is done, so they can do what the task asks. A task never reveals hidden money.
    public static EventRights From(Role role, EventAccess? row, bool isOwner = false, IEnumerable<string?>? taskAreas = null)
    {
        if (FullRoles.Contains(role) || (isOwner && role != Role.Viewer))
            return new(true, false, All(Level.Edit), true, true, true, true);
        var areas = row is null ? All(Level.View) : CleanAreas(row.Areas);
        var money = areas["budget"] != Level.Hidden;
        var fromTasks = new List<string>();
        if (CanEdit(role))
            foreach (var area in (taskAreas ?? []).Select(TaskTab).OfType<string>().Distinct())
            {
                if (areas[area] == Level.Edit || (area == "budget" && !money)) continue;
                areas[area] = Level.Edit;
                fromTasks.Add(area);
            }
        return row is null
            ? new(false, false, areas, true, false, false, false) { FromTasks = fromTasks }
            : new(false, true, areas, money, row.CanEditEvent, row.CanChangeStatus, row.CanManageAccess) { FromTasks = fromTasks };
    }

    // Which tab a task's Area works on. Areas with no tab of their own (On-site, Comms, Marketing) unlock nothing.
    private static readonly Dictionary<string, string> TabOfTaskArea = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Venue"] = "venue",
        ["Hotel"] = "staff", ["Travel"] = "staff", ["People"] = "staff",
        ["Speakers"] = "agenda", ["Catering"] = "food",
        ["Production"] = "kit", ["Kit"] = "kit", ["Design"] = "kit",
        ["Budget"] = "budget", ["Finance"] = "budget",
        ["Delegates"] = "attendees",
        ["Exhibitors"] = "sales", ["Pricing"] = "sales", ["Sales"] = "sales",
        ["Post-event"] = "post", ["Follow-up"] = "post", ["Reporting"] = "post",
    };
    public static string? TaskTab(string? taskArea) => taskArea is null ? null : TabOfTaskArea.GetValueOrDefault(taskArea.Trim());

    // The Areas of the open tasks this person owns, per event
    private static IQueryable<EventTask> OpenTasksOf(AppDb db, string userId) =>
        db.Tasks.Where(t => t.Status != TaskStatus.Done && t.Category != null && t.Owners.Any(o => o.UserId == userId));

    public static async Task<EventRights> ForEventAsync(AppDb db, CurrentUser me, string eventId)
    {
        if (FullRoles.Contains(me.Role)) return From(me.Role, null);
        var row = await db.EventAccess.AsNoTracking().FirstOrDefaultAsync(a => a.EventId == eventId && a.UserId == me.Id);
        var owner = await db.Events.Where(e => e.Id == eventId).Select(e => e.OwnerId).FirstOrDefaultAsync();
        var taskAreas = await OpenTasksOf(db, me.Id).Where(t => t.EventId == eventId).Select(t => t.Category).ToListAsync();
        return From(me.Role, row, owner == me.Id, taskAreas);
    }

    // Rights on every event at once (lists, dashboard)
    public static async Task<Func<string, EventRights>> MapAsync(AppDb db, CurrentUser me)
    {
        if (FullRoles.Contains(me.Role)) { var full = From(me.Role, null); return _ => full; }
        var rows = (await db.EventAccess.AsNoTracking().Where(a => a.UserId == me.Id).ToListAsync()).ToDictionary(r => r.EventId);
        var owned = (await db.Events.Where(e => e.OwnerId == me.Id).Select(e => e.Id).ToListAsync()).ToHashSet();
        var taskAreas = (await OpenTasksOf(db, me.Id).Select(t => new { t.EventId, t.Category }).ToListAsync())
            .GroupBy(t => t.EventId).ToDictionary(g => g.Key, g => g.Select(t => t.Category).ToList());
        var byEvent = rows.Keys.Concat(owned).Concat(taskAreas.Keys).Distinct().ToDictionary(id => id,
            id => From(me.Role, rows.GetValueOrDefault(id), owned.Contains(id), taskAreas.GetValueOrDefault(id)));
        var none = From(me.Role, null);
        return id => byEvent.GetValueOrDefault(id, none);
    }

    // Events whose tasks this person may not see (their own tasks there still show)
    public static async Task<List<string>> HiddenTaskEventsAsync(AppDb db, CurrentUser me)
    {
        if (FullRoles.Contains(me.Role)) return [];
        var rows = await db.EventAccess.AsNoTracking().Where(a => a.UserId == me.Id).ToListAsync();
        return rows.Where(r => CleanAreas(r.Areas)["tasks"] == Level.Hidden).Select(r => r.EventId).ToList();
    }

    // Day-to-day edits (tick tasks, add walk-ins): everyone but viewers
    public static bool CanEdit(Role role) => role != Role.Viewer;
    public static bool CanManageEvents(Role role) => FullRoles.Contains(role);
    public static bool CanManageSpeakerFees(Role role) => CanManageEvents(role) || role == Role.Finance;
    // Reports & ROI (every event's figures side by side): admins only (Ryan, 2 Dec)
    public static bool CanSeeReports(Role role) => role == Role.Admin;

    // Who may mark name badges printed: event team, or finance with full access; a custom grant needs attendees: edit
    public static bool CanMarkBadges(CurrentUser me, EventRights r) =>
        (me.Role is Role.Admin or Role.EventManager or Role.Staff || (me.Role == Role.Finance && r.Full)) && (!r.Custom || r.Edits("attendees"));
}

// The logged-in person, from the auth cookie
public sealed record CurrentUser(string Id, string Name, Role Role, string? AvatarColor)
{
    public static CurrentUser From(ClaimsPrincipal p) => new(
        p.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
        p.FindFirstValue(ClaimTypes.Name) ?? "",
        Enum.TryParse<Role>(p.FindFirstValue(ClaimTypes.Role), out var r) ? r : Role.Viewer,
        p.FindFirstValue("avatarColor"));
}

// Ready-made access sets so most people are set up with one click (same as the Node app's client/src/lib/access.js).
// Anything that matches none of them shows as "Custom".
public sealed record AccessPreset(string Key, string Name, string Note, IReadOnlyDictionary<string, Level> Areas,
    bool CanEditEvent = false, bool CanChangeStatus = false, bool CanManageAccess = false)
{
    public bool Matches(IReadOnlyDictionary<string, Level> areas, bool editEvent, bool status, bool manage) =>
        Access.Areas.All(a => areas.GetValueOrDefault(a.Key, Level.View) == Areas[a.Key])
        && editEvent == CanEditEvent && status == CanChangeStatus && manage == CanManageAccess;
}

public static class AccessPresets
{
    private static Dictionary<string, Level> Levels(Level fill, params (string Area, Level Level)[] overrides)
    {
        var d = Access.Areas.ToDictionary(a => a.Key, _ => fill);
        foreach (var (k, l) in overrides) d[k] = l;
        return d;
    }

    public static readonly AccessPreset[] All =
    [
        new("team", "Team member (no money)", "Works on tasks, kit and notes. Budget, prices and revenue hidden.",
            Levels(Level.View, ("tasks", Level.Edit), ("kit", Level.Edit), ("files", Level.Edit), ("budget", Level.Hidden), ("sales", Level.Hidden))),
        new("logistics", "Logistics & travel", "Plans the venue, people, hotels, travel, food and kit. No money.",
            Levels(Level.View, ("tasks", Level.Edit), ("venue", Level.Edit), ("staff", Level.Edit), ("food", Level.Edit), ("kit", Level.Edit), ("files", Level.Edit), ("budget", Level.Hidden), ("sales", Level.Hidden))),
        new("tasks", "Tasks only", "Sees the tasks and notes, nothing else.", Levels(Level.Hidden, ("tasks", Level.View), ("files", Level.View))),
        new("finance", "Finance", "Budget, prices and payments. Sees the rest.", Levels(Level.View, ("budget", Level.Edit), ("sales", Level.Edit), ("attendees", Level.Edit))),
        new("viewer", "See everything, change nothing", "Read-only, money included.", Levels(Level.View)),
        new("admin", "Event admin", "Can see and change everything on this event, and choose who else has access.", Levels(Level.Edit), true, true, true),
    ];

    public static AccessPreset? Find(string? key) => All.FirstOrDefault(p => p.Key == key);
    public static AccessPreset? Of(EventAccess row) =>
        All.FirstOrDefault(p => p.Matches(Access.CleanAreas(row.Areas), row.CanEditEvent, row.CanChangeStatus, row.CanManageAccess));

    public static readonly (string Key, string Label, string Hint)[] Abilities =
    [
        ("canEditEvent", "Change event details & settings", "Name, dates, venue, rates and the other settings"),
        ("canChangeStatus", "Change the event status", "e.g. Planning → Confirmed → Live"),
        ("canManageAccess", "Choose who else has access", "Add people to this event and change what they can do"),
    ];
    public static readonly Dictionary<string, string> AreaHint = new()
    {
        ["budget"] = "Also hides every cost, price and revenue figure on the other tabs",
        ["tasks"] = "\"Can see\" still lets them tick off tasks given to them",
        ["staff"] = "\"Can see\" still lets them update their own travel and hotel",
    };
    public static readonly (Level Level, string Label)[] LevelNames = [(Level.Hidden, "Hidden"), (Level.View, "Can see"), (Level.Edit, "Can edit")];

    // Only these logins can be given access per event: admins and event managers already have everything
    public static readonly Role[] NeedsAccess = [Role.Staff, Role.Finance, Role.Viewer];

    // "Edits tasks, kit · budget hidden"
    public static string Summary(IReadOnlyDictionary<string, Level> areas)
    {
        List<string> Named(Level l) => Access.Areas.Where(a => areas.GetValueOrDefault(a.Key, Level.View) == l).Select(a => a.Label.ToLowerInvariant()).ToList();
        var edit = Named(Level.Edit);
        var hidden = Named(Level.Hidden);
        var first = edit.Count == Access.Areas.Length ? "Edits everything" : edit.Count > 0 ? "Edits " + string.Join(", ", edit) : "Can only look";
        return hidden.Count > 0 ? $"{first} · {string.Join(", ", hidden)} hidden" : first;
    }

    public static string ToJson(IReadOnlyDictionary<string, Level> areas) =>
        JsonSerializer.Serialize(Access.Areas.ToDictionary(a => a.Key, a => areas.GetValueOrDefault(a.Key, Level.View).ToString().ToLowerInvariant()));
}
