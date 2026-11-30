using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;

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
    public bool Sees(string area) => Areas.TryGetValue(area, out var l) && l != Level.Hidden;
    public bool Edits(string area) => Areas.TryGetValue(area, out var l) && l == Level.Edit;
}

public static class Access
{
    public static readonly Role[] FullRoles = [Role.Admin, Role.EventManager];

    // One area per event tab (Overview is always visible). "budget" also covers every cost and revenue figure.
    public static readonly (string Key, string Label)[] Areas =
    [
        ("tasks", "Tasks"), ("staff", "Staff & travel"), ("agenda", "Agenda & speakers"), ("food", "Food"),
        ("kit", "Event materials"), ("budget", "Budget & revenue"), ("attendees", "Attendees"),
        ("sales", "Pricing & orders"), ("post", "Post-event"), ("files", "Files & notes"),
    ];

    private static Dictionary<string, Level> All(Level l) => Areas.ToDictionary(a => a.Key, _ => l);

    // Unknown areas dropped, missing ones view-only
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
        }
        catch (JsonException) { }
        return areas;
    }

    public static EventRights From(Role role, EventAccess? row, bool isOwner = false)
    {
        if (FullRoles.Contains(role) || (isOwner && role != Role.Viewer))
            return new(true, false, All(Level.Edit), true, true, true, true);
        if (row is null) return new(false, false, All(Level.View), true, false, false, false);
        var areas = CleanAreas(row.Areas);
        return new(false, true, areas, areas["budget"] != Level.Hidden, row.CanEditEvent, row.CanChangeStatus, row.CanManageAccess);
    }

    public static async Task<EventRights> ForEventAsync(AppDb db, CurrentUser me, string eventId)
    {
        if (FullRoles.Contains(me.Role)) return From(me.Role, null);
        var row = await db.EventAccess.AsNoTracking().FirstOrDefaultAsync(a => a.EventId == eventId && a.UserId == me.Id);
        var owner = await db.Events.Where(e => e.Id == eventId).Select(e => e.OwnerId).FirstOrDefaultAsync();
        return From(me.Role, row, owner == me.Id);
    }

    // Rights on every event at once (lists, dashboard)
    public static async Task<Func<string, EventRights>> MapAsync(AppDb db, CurrentUser me)
    {
        if (FullRoles.Contains(me.Role)) { var full = From(me.Role, null); return _ => full; }
        var rows = await db.EventAccess.AsNoTracking().Where(a => a.UserId == me.Id).ToListAsync();
        var owned = await db.Events.Where(e => e.OwnerId == me.Id).Select(e => e.Id).ToListAsync();
        var byEvent = rows.ToDictionary(r => r.EventId, r => From(me.Role, r));
        foreach (var id in owned) byEvent[id] = From(me.Role, null, isOwner: true);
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

    // Day-to-day edits (tick tasks, check in attendees): everyone but viewers
    public static bool CanEdit(Role role) => role != Role.Viewer;
    public static bool CanManageEvents(Role role) => FullRoles.Contains(role);

    // Same rule as canRunDesk / the check-in route: event team, or finance with full access; a custom grant needs attendees: edit
    public static bool CanRunDesk(CurrentUser me, EventRights r) =>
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
