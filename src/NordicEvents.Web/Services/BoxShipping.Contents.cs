using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

// What is in each tagged box, and sending a box on its own (no waybill). The catalogue items packed in a box go
// wherever the box goes: sent → in transit to its destination, marked arrived → at the box's new place.
public partial class BoxShipping
{
    public static readonly CatalogueCategory[] BoxTypes = [CatalogueCategory.ShippingBox, CatalogueCategory.FlightCase];
    public static readonly MaterialKind[] Packable = [MaterialKind.Stock, MaterialKind.Consumable, MaterialKind.Print];

    public static bool CanPackItem(CatalogueItem item) => item.Active && Packable.Contains(item.Kind) && !BoxTypes.Contains(item.Category);
    public static string PickValue(CatalogueItem item) => $"{item.Sku} · {item.Name}";

    // A place boxes are kept (store, office, partner warehouse), from where boxes are stored now
    public sealed record Store(string Name, string? City, string? Country, double? Lat, double? Lng);

    public static async Task<List<Store>> StoresAsync(AppDb db, Func<string, EventRights> rights) =>
        (await db.Assets.AsNoTracking().Where(a => a.Status == AssetStatus.InStorage || a.Status == AssetStatus.Reserved)
            .OrderBy(a => a.LocationName).ToListAsync())
        .Where(a => MaterialsService.CanSeeEvent(a.EventId, rights))
        .GroupBy(a => a.LocationName, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.First()).Select(a => new Store(a.LocationName, a.City, a.Country, a.Lat, a.Lng)).ToList();

    public static string Summary(IEnumerable<BoxItem> items)
    {
        var text = string.Join(", ", items.Where(i => i.CatalogueItem is not null)
            .OrderBy(i => i.CatalogueItem!.Name).Select(i => $"{i.Quantity}× {i.CatalogueItem!.Name}"));
        return text.Length <= 500 ? text : text[..497] + "…";
    }

    private async Task<Asset> PackableBoxAsync(string boxId)
    {
        var box = await db.Assets.Include(a => a.Items).ThenInclude(i => i.CatalogueItem).FirstOrDefaultAsync(a => a.Id == boxId)
            ?? throw new UserError("This box no longer exists.");
        var rights = await Access.MapAsync(db, user);
        if (!MaterialsService.CanChangeEvent(box.EventId, user, rights)) throw new UserError("You do not have permission to change this box.");
        if (Moving(box.Status)) throw new UserError("This box is on its way. Change what is in it once it has arrived.");
        if (await db.AssetMovements.AnyAsync(p => p.AssetId == box.Id && p.Shipment != null &&
            (p.Shipment.Status == ShipmentStatus.Draft || p.Shipment.Status == ShipmentStatus.Ready)))
            throw new UserError("This box is on a waybill waiting for the courier. Reopen the waybill to change what is in it.");
        return box;
    }

    // Counted stock can't be packed more times than the team owns it (when it has been counted)
    private async Task CheckOwnedAsync(CatalogueItem item, string boxId, int quantity)
    {
        if (item.Kind is not (MaterialKind.Stock or MaterialKind.Consumable) || CatalogueRules.NotCounted(item) || item.StockOnHand <= 0) return;
        var elsewhere = await db.BoxItems.Where(b => b.CatalogueItemId == item.Id && b.AssetId != boxId).SumAsync(b => (int?)b.Quantity) ?? 0;
        if (elsewhere + quantity > item.StockOnHand)
            throw new UserError($"{item.Name}: {item.StockOnHand} owned and {elsewhere} already packed in other boxes, so at most {Math.Max(0, item.StockOnHand - elsewhere)} can go in this one. Recount the stock on the catalogue item if that is wrong.");
    }

    private void Refresh(Asset box) => box.Contents = box.Items.Count == 0 ? null : Summary(box.Items);

    public Task<string> PackAsync(string boxId, string? pick, int quantity) => ChangeAsync(async () =>
    {
        if (quantity is < 1 or > 100000) throw new UserError("Enter how many, from 1 up.");
        var box = await PackableBoxAsync(boxId);
        var text = pick?.Trim() ?? "";
        var sku = text.Split(" · ", 2)[0].Trim();
        var item = await db.CatalogueItems.FirstOrDefaultAsync(c => c.Active && (c.Sku == sku || c.Id == text || c.Name == text))
            ?? throw new UserError("Pick an item from the catalogue list.");
        if (!CanPackItem(item)) throw new UserError($"{item.Name} can't be packed in a box (digital files, designs and boxes themselves stay out).");
        var row = box.Items.FirstOrDefault(i => i.CatalogueItemId == item.Id);
        var total = (row?.Quantity ?? 0) + quantity;
        await CheckOwnedAsync(item, box.Id, total);
        if (row is null) { row = new BoxItem { AssetId = box.Id, CatalogueItemId = item.Id, Quantity = quantity, PackedById = user.Id, CatalogueItem = item }; box.Items.Add(row); db.BoxItems.Add(row); }
        else row.Quantity = total;
        Refresh(box);
        box.LastSeenAt = DateTime.UtcNow;
        Log(box.EventId, "updated", "Asset", box.Id, $"Packed {quantity}× {item.Name} in {box.AssetTag}");
        return $"Packed {quantity}× {item.Name}.";
    });

    public Task<string> RepackAsync(string boxId, string rowId, int quantity) => ChangeAsync(async () =>
    {
        var box = await PackableBoxAsync(boxId);
        var row = box.Items.FirstOrDefault(i => i.Id == rowId) ?? throw new UserError("That item is no longer in this box.");
        var name = row.CatalogueItem?.Name ?? "item";
        if (quantity <= 0)
        {
            box.Items.Remove(row);
            db.BoxItems.Remove(row);
            Refresh(box);
            Log(box.EventId, "updated", "Asset", box.Id, $"Took {name} out of {box.AssetTag}");
            return $"Took {name} out of the box.";
        }
        if (quantity > 100000) throw new UserError("Enter a smaller number.");
        if (quantity == row.Quantity) return "Nothing changed.";
        await CheckOwnedAsync(row.CatalogueItem!, box.Id, quantity);
        var was = row.Quantity;
        row.Quantity = quantity;
        Refresh(box);
        Log(box.EventId, "updated", "Asset", box.Id, $"{name} in {box.AssetTag}: {was} → {quantity}");
        return $"{name}: now {quantity} in the box.";
    });

    // A new tagged box: where it is now and, if known, where it is going. The tag follows the printed labels:
    // NG-<type>-<next number>. A destination becomes a planned trip (an event's box is reserved for that event);
    // "Send this box" then starts from it, and the box can still be packed until it is sent.
    public Task<Asset> AddBoxAsync(string typeId, string? storeName, string? newName, string? city, string? country, string? notes,
        string? to = null, string? toName = null, string? toCity = null, string? toCountry = null) => ChangeAsync(async () =>
    {
        if (!Access.CanEdit(user.Role)) throw new UserError("You do not have permission to add boxes.");
        var type = await db.CatalogueItems.FirstOrDefaultAsync(c => c.Id == typeId && c.Active && BoxTypes.Contains(c.Category))
            ?? throw new UserError("Choose what kind of box it is.");
        var rights = await Access.MapAsync(db, user);
        var place = await WhereAsync(storeName, newName, city, country, rights);
        var tags = await db.Assets.Select(a => a.AssetTag).ToListAsync();
        var next = tags.Select(t => int.TryParse(t[(t.LastIndexOf('-') + 1)..], out var n) ? n : 0).DefaultIfEmpty().Max() + 1;
        var box = new Asset
        {
            AssetTag = $"NG-{type.Sku.Split('-')[0].ToUpperInvariant()}-{next:D3}", CatalogueItemId = type.Id, Status = AssetStatus.InStorage,
            LocationName = place.Name, City = place.City, Country = place.Country, Lat = place.Lat, Lng = place.Lng,
            Condition = "Good", Notes = Text(notes), LastSeenAt = DateTime.UtcNow
        };
        db.Assets.Add(box);
        var going = string.IsNullOrEmpty(to) ? null : await DestinationAsync(box, to, toName, toCity, toCountry, rights);
        if (going is not null)
        {
            if (going.EventId is not null) { box.Status = AssetStatus.Reserved; box.EventId = going.EventId; }
            db.AssetMovements.Add(new AssetMovement
            {
                Asset = box, AssetId = box.Id, EventId = going.EventId, FromLocation = box.LocationName, ToLocation = going.LocationName,
                Destination = JsonSerializer.Serialize(going, Json), Status = MovementStatus.Planned
            });
        }
        Log(going?.EventId, "created", "Asset", box.Id, $"Added box {box.AssetTag} at {place.Name}{(going is null ? "" : $", going to {going.LocationName}")}");
        return box;
    });

    // Where a box is going: to = "event:<id>", "store:<name>" or "new" (newName, city, country)
    private async Task<Destination> DestinationAsync(Asset box, string? to, string? newName, string? city, string? country, Func<string, EventRights> rights)
    {
        Destination place;
        if (to?.StartsWith("event:", StringComparison.Ordinal) == true)
        {
            var eventId = to["event:".Length..];
            var e = await db.Events.AsNoTracking().Include(x => x.Venue).FirstOrDefaultAsync(x => x.Id == eventId && ActiveEvents.Contains(x.Status));
            if (e is null || !MaterialsService.CanChangeEvent(e.Id, user, rights))
                throw new UserError("Choose an event you can edit that is still being planned or running.");
            if (box.Status == AssetStatus.Reserved && box.EventId is not null && box.EventId != e.Id)
                throw new UserError("This box is reserved for another event.");
            if (box.Status == AssetStatus.AtEvent && box.EventId == e.Id) throw new UserError("The box is already at that event.");
            place = new(e.Venue?.Name ?? e.Name, e.Venue?.City ?? e.City, e.Venue?.Country ?? e.Country, e.Venue?.Lat, e.Venue?.Lng, e.Id);
        }
        else
        {
            if (box.Status == AssetStatus.Reserved && box.EventId is not null)
                throw new UserError("This box is reserved for an event. Send it to that event.");
            var p = to == "new" ? await WhereAsync(null, newName, city, country, rights)
                : await WhereAsync(to?.StartsWith("store:", StringComparison.Ordinal) == true ? to["store:".Length..] : null, null, null, null, rights);
            place = new(p.Name, p.City, p.Country, p.Lat, p.Lng, null);
        }
        if (place.LocationName.Equals(box.LocationName, StringComparison.OrdinalIgnoreCase)) throw new UserError("The box is already there.");
        return place;
    }

    private async Task<Store> WhereAsync(string? storeName, string? newName, string? city, string? country, Func<string, EventRights> rights)
    {
        var name = Text(newName, 160);
        if (name is not null)
        {
            city = Text(city, 160); country = Text(country, 160);
            if (city is null || country is null) throw new UserError("Enter the new place's city and country.");
            var known = (await StoresAsync(db, rights)).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            return known ?? new Store(name, city, country, null, null);
        }
        var stores = await StoresAsync(db, rights);
        return stores.FirstOrDefault(p => p.Name.Equals(storeName?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new UserError("Choose where it is, or type a new place.");
    }

    // Send one box: it and everything in it are in transit until someone marks it arrived.
    // to = "event:<id>", "store:<name>" or "new" (newName, city, country).
    public Task<string> SendAsync(string boxId, string? to, string? newName, string? city, string? country,
        string? carrier, string? tracking, DateOnly? eta) => ChangeAsync(async () =>
    {
        var box = await PackableBoxAsync(boxId);
        if (!Sendable.Contains(box.Status)) throw new UserError($"A box that is {Fmt.Label(box.Status).ToLowerInvariant()} can't be sent.");
        var rights = await Access.MapAsync(db, user);
        var place = await DestinationAsync(box, to, newName, city, country, rights);
        var now = DateTime.UtcNow;
        var etaAt = eta?.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        if (etaAt < now.Date) throw new UserError("The expected arrival can't be in the past.");
        var returning = place.EventId is null && box.Status == AssetStatus.AtEvent;
        var trip = new AssetMovement
        {
            AssetId = box.Id, EventId = place.EventId ?? box.EventId, FromLocation = box.LocationName, ToLocation = place.LocationName,
            Destination = JsonSerializer.Serialize(place, Json), Contents = box.Contents, Dimensions = null,
            Carrier = Text(carrier, 120), TrackingNumber = Text(tracking, 120), ShipDate = now, EtaDate = etaAt,
            Status = MovementStatus.InTransit
        };
        db.AssetMovements.Add(trip);
        // A trip planned when the box was added is now this one
        await db.AssetMovements.Where(m => m.AssetId == box.Id && m.Status == MovementStatus.Planned && m.ShipmentId == null).ExecuteDeleteAsync();
        box.Status = returning ? AssetStatus.Returning : AssetStatus.InTransit;
        box.EventId = place.EventId ?? box.EventId;
        box.LastSeenAt = now;
        var pieces = box.Items.Sum(i => i.Quantity);
        Log(trip.EventId, "shipped", "Asset", box.Id,
            $"Sent {box.AssetTag} from {trip.FromLocation} to {place.LocationName}{(pieces > 0 ? $" with {pieces} {(pieces == 1 ? "item" : "items")} inside" : "")}");
        return $"{box.AssetTag} is on its way to {place.LocationName}{(pieces > 0 ? $" - {pieces} {(pieces == 1 ? "item" : "items")} inside now show as in transit" : "")}.";
    });

    // Where every packed copy of a catalogue item is: in a box at a place, or in a box on its way
    public sealed record Whereabouts(BoxItem Row, Asset Box, bool InTransit, string Place);

    public static async Task<List<Whereabouts>> WhereaboutsAsync(AppDb db, string itemId, Func<string, EventRights> rights)
    {
        var rows = await db.BoxItems.AsNoTracking().Include(b => b.Asset).Where(b => b.CatalogueItemId == itemId).ToListAsync();
        var moving = rows.Where(r => Moving(r.Asset!.Status)).Select(r => r.AssetId).ToArray();
        var trips = (await db.AssetMovements.AsNoTracking()
            .Where(m => moving.Contains(m.AssetId) && m.Status != MovementStatus.Planned && m.Status != MovementStatus.Booked && m.Status != MovementStatus.Delivered)
            .ToListAsync()).GroupBy(m => m.AssetId).ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.ShipDate ?? m.CreatedAt).First());
        return rows.Where(r => MaterialsService.CanSeeEvent(r.Asset!.EventId, rights)).Select(r =>
        {
            var box = r.Asset!;
            var inTransit = Moving(box.Status);
            var to = inTransit && trips.GetValueOrDefault(box.Id) is { } trip ? (Place(trip)?.LocationName ?? trip.ToLocation) : null;
            return new Whereabouts(r, box, inTransit, inTransit ? to ?? "destination not recorded" : box.LocationName);
        }).OrderBy(w => w.InTransit ? 0 : 1).ThenBy(w => w.Place).ToList();
    }

    // How many of each item are in boxes on the move (for the catalogue cards)
    public static async Task<Dictionary<string, int>> InTransitCountsAsync(AppDb db) =>
        await db.BoxItems.AsNoTracking().Where(b => b.Asset!.Status == AssetStatus.InTransit || b.Asset!.Status == AssetStatus.Returning)
            .GroupBy(b => b.CatalogueItemId).Select(g => new { g.Key, Qty = g.Sum(b => b.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty);
}
