using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

// An event's catalogue materials (the Node app's routes in server/routes/materials.js): add an item from the catalogue,
// dispatch everything planned, check it back in after the event. Each runs one at a time with the stock check.
public class MaterialsService(AppDb db)
{
    // Who may: anyone but viewers, and on a custom grant only with Event materials: edit (records.js kit + requireArea)
    public static bool MayChange(CurrentUser me, EventRights r) => Access.CanEdit(me.Role) && (!r.Custom || r.Edits("kit"));

    public static bool CanSeeEvent(string? eventId, Func<string, EventRights> rights) =>
        eventId is null || rights(eventId).Sees("kit");

    public static bool CanChangeEvent(string? eventId, CurrentUser user, Func<string, EventRights> rights) =>
        eventId is null ? Access.CanEdit(user.Role) : MayChange(user, rights(eventId));

    public enum Stage { Empty, Planning, Out, CheckedIn }
    public static Stage StageOf(IReadOnlyCollection<EventKitItem> rows)
    {
        if (rows.Count == 0) return Stage.Empty;
        if (rows.Any(r => MaterialBookings.Out.Contains(r.Status))) return Stage.Out;
        if (rows.All(r => r.Status is KitStatus.Returned or KitStatus.Consumed or KitStatus.Missing or KitStatus.NotNeeded)) return Stage.CheckedIn;
        return Stage.Planning;
    }

    // Once anything has gone out to the event, nothing more can be booked from the catalogue for it
    public static readonly KitStatus[] SentStates = [.. MaterialBookings.Out, KitStatus.Returned, KitStatus.Consumed];
    public static bool Sent(IEnumerable<EventKitItem> rows) => rows.Any(r => SentStates.Contains(r.Status));

    public async Task<string> AddFromCatalogueAsync(string eventId, string itemId, int quantity, string? dayBox, bool toOrder, bool allowClash, CurrentUser me)
    {
        var item = await db.CatalogueItems.AsNoTracking().FirstOrDefaultAsync(c => c.Id == itemId && c.Active) ?? throw new UserError("Pick an item from the catalogue");
        if (item.Kind == MaterialKind.Digital) quantity = 1;
        if (quantity < 1) throw new UserError("Quantity must be 1 or more");
        dayBox = string.IsNullOrEmpty(dayBox) ? null : dayBox;
        if (dayBox is not null && !System.Text.RegularExpressions.Regex.IsMatch(dayBox, "^(pre|[1-7])$")) throw new UserError("Pick a day box");
        await using var tx = await db.Database.BeginTransactionAsync();
        string summary = "";
        await MaterialBookings.ProtectAsync(db, me, [item.Id], eventId, allowClash, async () =>
        {
            var e = await db.Events.FirstAsync(x => x.Id == eventId);
            if (e.Status is EventStatus.Cancelled or EventStatus.Closed) throw new UserError("Reopen this event before booking materials");
            if (await db.Kit.AnyAsync(k => k.EventId == eventId && SentStates.Contains(k.Status)))
                throw new UserError("This event's materials have already been dispatched - add extra items as a separate shipment on the Event materials tab");
            var order = toOrder && MaterialBookings.Counted.Contains(item.Kind);
            var status = order ? KitStatus.ToOrder : KitStatus.Requested;
            var holding = MaterialBookings.Planned.Where(s => s != KitStatus.ToOrder).ToArray();
            var existing = await db.Kit.FirstOrDefaultAsync(k => k.EventId == eventId && k.CatalogueItemId == item.Id && k.DayBox == dayBox
                && (order ? k.Status == status : holding.Contains(k.Status)));
            EventKitItem row;
            if (existing is not null) { existing.Quantity = item.Kind == MaterialKind.Digital ? 1 : existing.Quantity + quantity; row = existing; }
            else
            {
                row = new EventKitItem { EventId = eventId, CatalogueItemId = item.Id, Quantity = quantity, DayBox = dayBox, Status = status, SortOrder = await db.Kit.CountAsync(k => k.EventId == eventId) };
                db.Kit.Add(row);
            }
            var job = false;
            if (item.Kind == MaterialKind.Design && !await db.DesignJobs.AnyAsync(j => j.EventId == eventId && j.CatalogueItemId == item.Id))
            {
                db.DesignJobs.Add(new DesignJob
                {
                    Title = $"{item.Section ?? item.Name} – {e.Name}", Type = "Adapt for this event", EventId = eventId, CatalogueItemId = item.Id, Copies = quantity,
                    NeededBy = (e.ShipBy ?? e.StartDate).AddDays(-3), RequestedById = me.Id,
                    Markets = string.Join(" · ", new[] { e.Country, item.Language }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } m ? m : null,
                });
                job = true;
            }
            await db.SaveChangesAsync();
            summary = $"Added {quantity}× {item.Name} to the materials list{(job ? " (design request sent)" : "")}";
            db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = "created", Entity = "EventKitItem", EntityId = row.Id, Summary = summary });
            await db.SaveChangesAsync();
        });
        await tx.CommitAsync();
        return summary;
    }

    // Everything planned leaves the warehouse
    public async Task<int> DispatchAsync(string eventId, CurrentUser me)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var rows = await db.Kit.Include(k => k.CatalogueItem).Where(k => k.EventId == eventId && MaterialBookings.Planned.Contains(k.Status)).ToListAsync();
        var physical = rows.Where(k => k.CatalogueItem?.Kind != MaterialKind.Digital).ToList();
        var digital = rows.Where(k => k.CatalogueItem?.Kind == MaterialKind.Digital).ToList();
        if (physical.Count == 0) throw new UserError("Nothing on the list is waiting to be dispatched");
        await MaterialBookings.ProtectAsync(db, me, physical.Select(r => r.CatalogueItemId), eventId, false, async () =>
        {
            foreach (var k in physical) k.Status = KitStatus.Shipped;
            // Digital assets aren't packed: they're done once they're on the list
            foreach (var k in digital) k.Status = KitStatus.Consumed;
            foreach (var k in physical.Where(k => k.CatalogueItem is { } c && MaterialBookings.Counted.Contains(c.Kind)))
                db.StockMovements.Add(new StockMovement { CatalogueItemId = k.CatalogueItemId!, EventId = eventId, Type = StockMovementType.Dispatch, Quantity = k.Quantity, UserId = me.Id });
            db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = "shipped", Entity = "EventKitItem", Summary = $"Dispatched {physical.Count} lines of materials ({physical.Sum(k => k.Quantity)} pieces)" });
            await db.SaveChangesAsync();
        });
        await tx.CommitAsync();
        return physical.Count;
    }

    public sealed record Count(int Returned, int Damaged, int Missing, int Leftover, string? Note);

    // After the event: stock returned / damaged / missing; printed and consumable items counted back in unused
    public async Task<int> CheckInAsync(string eventId, IReadOnlyDictionary<string, Count> counts, CurrentUser me)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(148415, 813)");
        var rows = await db.Kit.Include(k => k.CatalogueItem).Where(k => k.EventId == eventId && MaterialBookings.Out.Contains(k.Status)).ToListAsync();
        if (rows.Count == 0) throw new UserError("Nothing from this event is waiting to come back");
        var stockDown = new Dictionary<string, int>();
        var lost = 0;
        void Move(CatalogueItem? item, StockMovementType type, int qty, string? note)
        {
            if (item is null || qty == 0) return;
            db.StockMovements.Add(new StockMovement { CatalogueItemId = item.Id, EventId = eventId, Type = type, Quantity = qty, Note = note, UserId = me.Id });
        }
        foreach (var k in rows)
        {
            var c = counts.GetValueOrDefault(k.Id) ?? new Count(k.Quantity, 0, 0, 0, null);
            if (c.Returned < 0 || c.Damaged < 0 || c.Missing < 0 || c.Leftover < 0) throw new UserError("Counts must be whole numbers of 0 or more");
            var item = k.CatalogueItem;
            var name = item?.Name ?? k.ItemName ?? "item";
            if (item is null || item.Kind == MaterialKind.Stock)
            {
                if (c.Returned + c.Damaged + c.Missing != k.Quantity) throw new UserError($"{name}: {k.Quantity} went out - count each one as returned, damaged or missing");
                k.Status = c.Returned == k.Quantity || c.Returned + c.Damaged > 0 ? KitStatus.Returned : KitStatus.Missing;
                k.QuantityReturned = c.Returned;
                k.QuantityDamaged = c.Damaged == 0 ? null : c.Damaged;
                k.QuantityMissing = c.Missing == 0 ? null : c.Missing;
                Move(item, StockMovementType.Return, c.Returned, c.Note);
                Move(item, StockMovementType.Damaged, c.Damaged, c.Note);
                Move(item, StockMovementType.Missing, c.Missing, c.Note);
                lost += c.Damaged + c.Missing;
                if (item is not null && c.Damaged + c.Missing > 0) stockDown[item.Id] = stockDown.GetValueOrDefault(item.Id) + c.Damaged + c.Missing;
            }
            else
            {
                if (c.Leftover > k.Quantity) throw new UserError($"{name}: more counted back than were sent");
                k.Status = KitStatus.Consumed;
                k.QuantityLeftover = c.Leftover;
                Move(item, StockMovementType.Leftover, c.Leftover, "Unused - back in store");
                if (item.Kind == MaterialKind.Consumable && k.Quantity - c.Leftover > 0) stockDown[item.Id] = stockDown.GetValueOrDefault(item.Id) + k.Quantity - c.Leftover;
            }
        }
        db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = "returned", Entity = "EventKitItem", Summary = $"Materials returned{(lost > 0 ? $" - {lost} damaged or missing" : "")}" });
        await db.SaveChangesAsync();
        // Stock can't go below zero
        foreach (var (itemId, by) in stockDown)
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"CatalogueItem\" SET \"stockOnHand\" = GREATEST(0, \"stockOnHand\" - {by}) WHERE id = {itemId}");
        await tx.CommitAsync();
        return lost;
    }
}
