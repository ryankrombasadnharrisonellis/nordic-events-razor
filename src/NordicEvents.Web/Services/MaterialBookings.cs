using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

// Catalogue stock booked by date (the Node app's server/lib/material-bookings.js). An event holds the counted items on its
// materials list from the day they ship (ship-by, else a week before) to the day they're back (return-by, else a week
// after). A change that leaves any day short where it wasn't before is refused, unless the one login allowed to
// approve exceptions ticks "approve".
public static class MaterialBookings
{
    public static readonly KitStatus[] Planned = [KitStatus.ToOrder, KitStatus.Requested, KitStatus.Reserved, KitStatus.Packed];
    public static readonly KitStatus[] Out = [KitStatus.Shipped, KitStatus.AtVenue, KitStatus.Returning];
    public static readonly KitStatus[] Live = [.. Planned, .. Out];
    public static readonly MaterialKind[] Counted = [MaterialKind.Stock, MaterialKind.Consumable];
    private static readonly KitStatus[] Held = Live.Where(s => s != KitStatus.ToOrder).ToArray();

    public sealed record Booking(string EventId, string EventName, DateTime Start, DateTime End, int Qty, KitStatus Status, int From, int To);
    public sealed record Holder(string EventId, string Name, DateTime Start, DateTime End, int Qty);
    public sealed record Availability(int Owned, int Held, int Free, List<Holder> Holders);
    public sealed record Clash(int Owned, int Free, int Wanted, bool Short, List<Holder> Holders);

    public static (DateTime From, DateTime To) WindowOf(Event e) => (e.ShipBy ?? e.StartDate.AddDays(-7), e.ReturnBy ?? e.EndDate.AddDays(7));
    private static int UtcDay(DateTime d) => (int)Math.Floor((DateTime.SpecifyKind(d, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalDays);

    // Half-open day window [from, to + 1). Cancelled and closed events release planned kit but still hold what was sent.
    private static (int, int)? BookingWindow(Event e, KitStatus status)
    {
        if (e.Status is EventStatus.Cancelled or EventStatus.Closed && !Out.Contains(status)) return null;
        // No dates yet: planned kit holds no stock (the stock check runs when the dates are added). Sent kit still holds it.
        if (e.DatesTbc && !Out.Contains(status)) return null;
        var (from, to) = WindowOf(e);
        return (UtcDay(from), UtcDay(to) + 1);
    }

    public static async Task<Dictionary<string, List<Booking>>> CommitmentsAsync(AppDb db, IReadOnlyCollection<string>? ids = null)
    {
        if (ids is { Count: 0 }) return [];
        var rows = await (from k in db.Kit
                          join c in db.CatalogueItems on k.CatalogueItemId equals c.Id
                          join e in db.Events on k.EventId equals e.Id
                          where Held.Contains(k.Status) && Counted.Contains(c.Kind) && (ids == null || ids.Contains(c.Id))
                          select new { ItemId = c.Id, k.Quantity, k.Status, Event = e }).AsNoTracking().ToListAsync();
        var byItem = new Dictionary<string, List<Booking>>();
        foreach (var r in rows)
            if (BookingWindow(r.Event, r.Status) is var (from, to))
                (byItem.TryGetValue(r.ItemId, out var list) ? list : byItem[r.ItemId] = []).Add(new(r.Event.Id, r.Event.Name, r.Event.StartDate, r.Event.EndDate, r.Quantity, r.Status, from, to));
        return byItem;
    }

    private static IEnumerable<int> Boundaries(IEnumerable<Booking> rows) => rows.SelectMany(r => new[] { r.From, r.To }).Distinct().Order();
    private static IEnumerable<Booking> OnDay(IEnumerable<Booking> rows, int day) => rows.Where(r => r.From <= day && day < r.To);

    public static Availability? AvailabilityOf(CatalogueItem item, Event e, Dictionary<string, List<Booking>> committed)
    {
        if (!Counted.Contains(item.Kind)) return null;
        var (s, en) = WindowOf(e);
        var (start, end) = (UtcDay(s), UtcDay(en));
        var others = committed.GetValueOrDefault(item.Id, []).Where(r => r.EventId != e.Id && r.From <= end && r.To > start).ToList();
        var days = new[] { start }.Concat(Boundaries(others).Where(d => d > start && d <= end));
        var held = days.Max(d => OnDay(others, d).Sum(r => r.Qty));
        var holders = others.GroupBy(r => r.EventId).Select(g => new Holder(g.Key, g.First().EventName, g.First().Start, g.First().End, g.Sum(r => r.Qty))).ToList();
        return new(item.StockOnHand, held, Math.Max(0, item.StockOnHand - held), holders);
    }

    // Rows on this event's list that another event also holds on overlapping dates (kit loaded with its catalogue items)
    public static Dictionary<string, Clash> EventClashes(Event e, Dictionary<string, List<Booking>> committed)
    {
        var outp = new Dictionary<string, Clash>();
        foreach (var row in e.Kit)
        {
            if (row.CatalogueItem is null || !Held.Contains(row.Status)) continue;
            var a = AvailabilityOf(row.CatalogueItem, e, committed);
            var wanted = committed.GetValueOrDefault(row.CatalogueItemId!, []).Where(b => b.EventId == e.Id).Sum(b => b.Qty);
            // Only a clash when another event holds it on overlapping dates; simply not having enough shows as "to print / order"
            if (a is null || wanted == 0 || a.Holders.Count == 0) continue;
            outp[row.Id] = new(a.Owned, a.Free, wanted, wanted > a.Free, a.Holders);
        }
        return outp;
    }

    public static async Task<bool> CanOverrideAsync(AppDb db, CurrentUser me)
    {
        var who = (Environment.GetEnvironmentVariable("MATERIAL_CLASH_OVERRIDE_USERNAME") ?? "susy").Trim();
        return await db.Users.AnyAsync(u => u.Id == me.Id && u.Active && u.Username == who);
    }

    private sealed record Snap(string Id, string Name, int StockOnHand, List<Booking> Rows);

    private static async Task<List<Snap>> SnapshotAsync(AppDb db, List<string> ids)
    {
        var items = await db.CatalogueItems.AsNoTracking().Where(c => ids.Contains(c.Id) && Counted.Contains(c.Kind)).ToListAsync();
        var booked = await CommitmentsAsync(db, items.Select(i => i.Id).ToList());
        return items.Select(i => new Snap(i.Id, i.Name, i.StockOnHand, booked.GetValueOrDefault(i.Id, []))).ToList();
    }

    // The first day (from fromDay on) where the shortage is worse than before: how many are needed then and by whom
    private static (int Needed, List<Booking> Active)? Worsened(Snap before, Snap after, int? fromDay)
    {
        var days = Boundaries(before.Rows.Concat(after.Rows)).Where(d => fromDay is null || d >= fromDay).ToList();
        if (fromDay is { } f) days.Insert(0, f);
        foreach (var day in days)
        {
            var prior = OnDay(before.Rows, day).Sum(r => r.Qty) - before.StockOnHand;
            var active = OnDay(after.Rows, day).ToList();
            var needed = active.Sum(r => r.Qty);
            if (needed - after.StockOnHand > Math.Max(0, prior)) return (needed, active);
        }
        return null;
    }

    // Run a change that can affect catalogue stock: inside the caller's transaction, one at a time (advisory lock),
    // refused when it leaves any day shorter than before
    public static async Task ProtectAsync(AppDb db, CurrentUser me, IEnumerable<string?> ids, string? eventId, bool allowOverride, Func<Task> work, bool futureOnly = false)
    {
        var itemIds = ids.OfType<string>().Distinct().ToList();
        if (itemIds.Count == 0) { await work(); return; }
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(148415, 813)");
        var before = (await SnapshotAsync(db, itemIds)).ToDictionary(s => s.Id);
        await work();
        var conflicts = new List<string>();
        foreach (var after in await SnapshotAsync(db, itemIds))
        {
            var shortage = Worsened(before.GetValueOrDefault(after.Id) ?? after with { Rows = [] }, after, futureOnly ? UtcDay(DateTime.UtcNow) : null);
            if (shortage is { } sh)
                conflicts.Add($"{after.Name}: {sh.Needed} needed, {after.StockOnHand} in stock ({string.Join(", ", sh.Active.Select(a => a.EventName).Distinct())})");
        }
        if (conflicts.Count == 0) return;
        if (!allowOverride || !await CanOverrideAsync(db, me))
            throw new UserError($"Material booking blocked. {conflicts[0]}{(conflicts.Count > 1 ? $" and {conflicts.Count - 1} more" : "")}. Only Susy can approve an exception.");
        db.Activities.Add(new Activity
        {
            EventId = eventId, UserId = me.Id, Action = "material_clash_override", Entity = "CatalogueItem", EntityId = itemIds.Count == 1 ? itemIds[0] : null,
            Summary = $"Material booking override: {string.Join(" · ", conflicts)}",
        });
        await db.SaveChangesAsync();
    }
}
