using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Security;

// Who sees what (Ryan, 10 Dec 2026: copied from the Design & Marketing Hub's way of doing it). One table says, for each
// role, what it sees and changes on every event tab: WhoSeesWhat.Tabs below. Admins and event managers can do
// everything everywhere; an event's lead (Event.Owner) can do everything on their own event unless they are a viewer.
// Nothing is set per person or per event. Always decided here on the server - pages leave out what is hidden rather
// than hiding it in the browser. The /access page shows the same table to everyone.
public enum Level { Hidden, View, Edit }

public sealed record EventRights(bool Full, IReadOnlyDictionary<string, Level> Areas)
{
    // Money (every cost, price and revenue figure) shows wherever the Budget tab does
    public bool Money => Sees("budget");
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
        ("kit", "Event materials"), ("budget", "Budget"), ("attendees", "Attendees"),
        ("sales", "Pricing & orders"), ("post", "Post-event"), ("files", "Files & notes"),
    ];

    public static string AreaLabel(string area) => Areas.First(a => a.Key == area).Label;

    private static readonly IReadOnlyDictionary<string, Level> Everything = Areas.ToDictionary(a => a.Key, _ => Level.Edit);

    public static EventRights From(Role role, bool isOwner = false) =>
        FullRoles.Contains(role) || (isOwner && role != Role.Viewer)
            ? new(true, Everything)
            : new(false, WhoSeesWhat.Tabs[role].ToDictionary(t => t.Key, t => t.Value.Level));

    public static async Task<EventRights> ForEventAsync(AppDb db, CurrentUser me, string eventId)
    {
        if (FullRoles.Contains(me.Role)) return From(me.Role);
        var owner = await db.Events.Where(e => e.Id == eventId).Select(e => e.OwnerId).FirstOrDefaultAsync();
        return From(me.Role, owner == me.Id);
    }

    // Rights on every event at once (lists, dashboard)
    public static async Task<Func<string, EventRights>> MapAsync(AppDb db, CurrentUser me)
    {
        var usual = From(me.Role);
        if (usual.Full) return _ => usual;
        var owned = (await db.Events.Where(e => e.OwnerId == me.Id).Select(e => e.Id).ToListAsync()).ToHashSet();
        var lead = From(me.Role, isOwner: true);
        return id => owned.Contains(id) ? lead : usual;
    }

    // Events whose tasks this person may not see (their own tasks there still show): none, unless the table hides
    // Tasks for their role - then every event they don't lead
    public static async Task<List<string>> HiddenTaskEventsAsync(AppDb db, CurrentUser me) =>
        From(me.Role).Sees("tasks") ? [] : await db.Events.Where(e => e.OwnerId != me.Id).Select(e => e.Id).ToListAsync();

    // Day-to-day edits (tick tasks, add walk-ins): everyone but viewers
    public static bool CanEdit(Role role) => role != Role.Viewer;
    public static bool CanManageEvents(Role role) => FullRoles.Contains(role);
    public static bool CanManageSpeakerFees(Role role) => CanManageEvents(role) || role == Role.Finance;
    // Reports & ROI (every event's figures side by side): admins only (Ryan, 2 Dec)
    public static bool CanSeeReports(Role role) => role == Role.Admin;

    // Who may mark name badges printed: full access on the event, or staff (they run the desk)
    public static bool CanMarkBadges(CurrentUser me, EventRights r) => r.Full || (me.Role == Role.Staff && r.Sees("attendees"));
}

// One cell of the table: the level, and what someone who can only see the tab may still do there
public sealed record Cell(Level Level, string? Also = null);

public static class WhoSeesWhat
{
    private static Cell See(string? also = null) => new(Level.View, also);
    private static Cell Change(string? also = null) => new(Level.Edit, also);

    // Change a role's rights here and only here. Admins and event managers are not listed: they change everything.
    // "Also" notes describe the small extras a record kind allows a role that can only see its tab
    // (Records/Kinds*.cs Perms); a test checks the two agree.
    public static readonly IReadOnlyDictionary<Role, IReadOnlyDictionary<string, Cell>> Tabs = new Dictionary<Role, IReadOnlyDictionary<string, Cell>>
    {
        [Role.Staff] = new Dictionary<string, Cell>
        {
            ["tasks"] = See("Adds, changes and ticks off their own tasks"),
            ["venue"] = See(),
            ["staff"] = See("Changes their own travel and hotel"),
            ["agenda"] = See(),
            ["food"] = See(),
            ["kit"] = Change(),
            ["budget"] = See(),
            ["attendees"] = See("Adds walk-ins and marks badges printed"),
            ["sales"] = See(),
            ["post"] = Change(),
            ["files"] = Change(),
        },
        [Role.Finance] = new Dictionary<string, Cell>
        {
            ["tasks"] = See("Adds, changes and ticks off their own tasks"),
            ["venue"] = See(),
            ["staff"] = See(),
            ["agenda"] = See(),
            ["food"] = See(),
            ["kit"] = See(),
            ["budget"] = Change("Also sets the event's rates and prices"),
            ["attendees"] = See("Records payments"),
            ["sales"] = See("Records invoices and payments for stands"),
            ["post"] = Change(),
            ["files"] = Change(),
        },
        [Role.Viewer] = Access.Areas.ToDictionary(a => a.Key, _ => See()),
    };

    public static readonly Role[] Listed = [Role.Staff, Role.Finance, Role.Viewer];

    // Across the app (outside an event), straight from the rules in Access
    public static readonly (string What, Func<Role, bool> Who)[] Abilities =
    [
        ("Create events, change their details and status, give out tasks", Access.CanManageEvents),
        ("Change speaker fees", Access.CanManageSpeakerFees),
        ("Reports & ROI", Access.CanSeeReports),
        ("Log in as someone else to check what they see", r => r == Role.Admin),
    ];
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
