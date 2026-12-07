using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

public partial class BoxShipping(AppDb db, CurrentUser user)
{
    public static readonly AssetStatus[] Sendable = [AssetStatus.InStorage, AssetStatus.Reserved, AssetStatus.AtEvent];
    public static readonly EventStatus[] ActiveEvents = [EventStatus.Planning, EventStatus.Confirmed, EventStatus.Live];

    public static bool Moving(AssetStatus status) => status is AssetStatus.InTransit or AssetStatus.Returning;
    public static bool Open(ShipmentStatus status) => status is ShipmentStatus.Draft or ShipmentStatus.Ready;
    public static string Step(ShipmentStatus status) => status switch
    {
        ShipmentStatus.Draft => "Waybill to do",
        ShipmentStatus.Ready => "Ready to send",
        ShipmentStatus.InTransit => "On the way",
        _ => "Arrived"
    };

    public sealed record Destination(string LocationName, string? City, string? Country, double? Lat, double? Lng, string? EventId);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static Destination? Place(AssetMovement? movement)
    {
        if (movement?.Destination is not { } json) return null;
        try { return JsonSerializer.Deserialize<Destination>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static string? Text(string? value, int max = 500) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];

    private void Log(string? eventId, string action, string entity, string id, string summary) =>
        db.Activities.Add(new() { UserId = user.Id, EventId = eventId, Action = action, Entity = entity, EntityId = id, Summary = summary });

    // A single short transaction serializes requests across shipment and box pages. Number allocation and partial
    // arrival checks therefore see prior committed updates, including when two boxes arrive at the same time.
    private async Task<T> ChangeAsync<T>(Func<Task<T>> change)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(862914, 1)");
        var result = await change();
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return result;
    }

    private static readonly HashSet<string> Eu = new(
        "Austria|Belgium|Bulgaria|Croatia|Cyprus|Czechia|Czech Republic|Denmark|Estonia|Finland|France|Germany|Greece|Hungary|Ireland|Italy|Latvia|Lithuania|Luxembourg|Malta|Netherlands|Poland|Portugal|Romania|Slovakia|Slovenia|Spain|Sweden".Split('|'),
        StringComparer.OrdinalIgnoreCase);
    public static bool NeedsCustoms(string? from, string? to) =>
        !string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to) &&
        !from.Trim().Equals(to.Trim(), StringComparison.OrdinalIgnoreCase) && !(Eu.Contains(from.Trim()) && Eu.Contains(to.Trim()));

    private sealed record Address(string? Company, string? Street, string? Postcode, string? City, string? Country, string? Contact, string? Phone, string? Email)
    {
        public static Address Sender(Shipment s) => new(s.FromCompany, s.FromAddress, s.FromPostcode, s.FromCity, s.FromCountry, s.FromContact, s.FromPhone, s.FromEmail);
        public static Address Receiver(Shipment s) => new(s.ToCompany, s.ToAddress, s.ToPostcode, s.ToCity, s.ToCountry, s.ToContact, s.ToPhone, s.ToEmail);
        public static Address ForEvent(Event e) => new(e.Venue?.Name, e.DeliveryAddress ?? e.Venue?.Address, e.Venue?.Postcode,
            e.Venue?.City ?? e.City, e.Venue?.Country ?? e.Country, e.DeliveryContact ?? e.Venue?.ContactName, e.Venue?.ContactPhone, e.Venue?.ContactEmail);
        public static Address Blank { get; } = new(null, null, null, null, null, null, null, null);
    }

    private async Task<Address> LastAddress(string name, Func<string, EventRights> rights)
    {
        var rows = await db.Shipments.AsNoTracking().Where(s => s.Status != ShipmentStatus.Draft &&
            ((s.FromName == name || s.FromCompany == name) && s.FromAddress != null ||
             (s.ToName == name || s.ToCompany == name) && s.ToAddress != null))
            .OrderByDescending(s => s.CreatedAt).ToListAsync();
        var last = rows.FirstOrDefault(s => MaterialsService.CanSeeEvent(s.EventId, rights));
        return last is null ? Address.Blank :
            (last.FromName == name || last.FromCompany == name) && last.FromAddress is not null ? Address.Sender(last) : Address.Receiver(last);
    }

    public Task<Shipment> DraftAsync(IReadOnlyCollection<string> ids, Dictionary<string, string?> contents,
        string? eventId, string? destinationName, string? city, string? country, double? lat, double? lng) => ChangeAsync(async () =>
    {
        var keys = ids.Distinct().ToArray();
        if (keys.Length is 0 or > 100) throw new UserError("Pick between 1 and 100 boxes to send.");
        var rights = await Access.MapAsync(db, user);
        var boxes = await db.Assets.Include(a => a.CatalogueItem).Where(a => keys.Contains(a.Id)).OrderBy(a => a.AssetTag).ToListAsync();
        if (boxes.Count != keys.Length || boxes.Any(a => !Sendable.Contains(a.Status) || !MaterialsService.CanChangeEvent(a.EventId, user, rights)))
            throw new UserError("One or more selected boxes cannot be sent. Refresh the list and try again.");
        var from = boxes[0];
        if (boxes.Any(a => a.LocationName != from.LocationName))
            throw new UserError("Send boxes from one collection point at a time.");
        var e = eventId is null ? null : await db.Events.Include(x => x.Venue).FirstOrDefaultAsync(x => x.Id == eventId && ActiveEvents.Contains(x.Status));
        if (eventId is not null && (e is null || !MaterialsService.CanChangeEvent(e.Id, user, rights)))
            throw new UserError("Choose an event you can edit that is still being planned or running.");
        if (boxes.Any(a => a.Status == AssetStatus.Reserved && a.EventId is not null && a.EventId != eventId))
            throw new UserError("Reserved boxes must go to the event they are booked for.");
        if (await db.AssetMovements.AnyAsync(p => keys.Contains(p.AssetId) && p.Shipment != null &&
            (p.Shipment.Status == ShipmentStatus.Draft || p.Shipment.Status == ShipmentStatus.Ready)))
            throw new UserError("A selected box is already on an open shipment.");

        var manualName = Text(destinationName, 160);
        var destination = manualName ?? e?.Venue?.Name ?? e?.Name;
        if (destination is null) throw new UserError("Enter the destination name, city and country.");
        if (string.Equals(destination, from.LocationName, StringComparison.OrdinalIgnoreCase))
            throw new UserError("The boxes are already at that location.");
        if (lat.HasValue != lng.HasValue || lat is { } y && (!double.IsFinite(y) || Math.Abs(y) > 90) ||
            lng is { } x && (!double.IsFinite(x) || Math.Abs(x) > 180))
            throw new UserError("Enter both valid map coordinates or leave both blank.");

        var sourceEvent = from.Status == AssetStatus.AtEvent ? from.EventId : null;
        var target = e?.Id == sourceEvent ? null : e;
        var linkedEvent = target?.Id ?? sourceEvent;
        var origin = sourceEvent is null ? null : await db.Events.AsNoTracking().Include(x => x.Venue).FirstOrDefaultAsync(x => x.Id == sourceEvent);
        var sender = origin is null ? await LastAddress(from.LocationName, rights) : Address.ForEvent(origin);
        var venue = manualName is null ? target : null;
        var receiver = venue is null ? await LastAddress(destination, rights) : Address.ForEvent(venue);
        var known = await db.Assets.AsNoTracking().Where(a => a.LocationName == destination &&
            a.Status != AssetStatus.InTransit && a.Status != AssetStatus.Returning).ToListAsync();
        var pin = known.FirstOrDefault(a => MaterialsService.CanSeeEvent(a.EventId, rights));
        city = Text(city, 160) ?? receiver.City ?? pin?.City;
        country = Text(country, 160) ?? receiver.Country ?? pin?.Country;
        if (city is null || country is null) throw new UserError("Enter the destination city and country.");
        var place = new Destination(destination, city, country,
            lat ?? venue?.Venue?.Lat ?? pin?.Lat,
            lng ?? venue?.Venue?.Lng ?? pin?.Lng, target?.Id);
        var prefix = $"NE{DateTime.UtcNow:yy}-";
        var numbers = await db.Shipments.Where(s => s.Number.StartsWith(prefix)).Select(s => s.Number).ToListAsync();
        var next = numbers.Select(n => int.TryParse(n[prefix.Length..], out var value) ? value : 0).DefaultIfEmpty().Max() + 1;
        var customs = NeedsCustoms(sender.Country ?? from.Country, country);
        var shipment = new Shipment
        {
            Number = $"{prefix}{next:D4}", EventId = linkedEvent, CreatedById = user.Id,
            FromName = from.LocationName, FromCompany = sender.Company, FromAddress = sender.Street, FromPostcode = sender.Postcode,
            FromCity = sender.City ?? from.City, FromCountry = sender.Country ?? from.Country, FromContact = sender.Contact, FromPhone = sender.Phone, FromEmail = sender.Email,
            ToName = destination, ToCompany = receiver.Company, ToAddress = receiver.Street, ToPostcode = receiver.Postcode,
            ToCity = city, ToCountry = country, ToContact = receiver.Contact, ToPhone = receiver.Phone, ToEmail = receiver.Email,
            ToLat = place.Lat, ToLng = place.Lng, Carrier = target?.Courier ?? origin?.Courier,
            Instructions = target?.DeliveryInstructions, CollectionDate = target?.ShipBy,
            DeliverBy = target?.SetupDate ?? target?.StartDate, Currency = target?.Currency ?? origin?.Currency ?? "GBP",
            Customs = customs, CustomsReason = customs ? (target is null && origin is not null ? "Return of goods after an event" : "Temporary export for an event") : null
        };
        foreach (var box in boxes)
        {
            var packed = Text(contents.GetValueOrDefault(box.Id)) ?? box.Contents;
            shipment.Parcels.Add(new()
            {
                AssetId = box.Id, EventId = linkedEvent, FromLocation = from.LocationName, ToLocation = destination,
                Destination = JsonSerializer.Serialize(place, Json), Contents = packed, Dimensions = box.CatalogueItem?.Dimensions,
                Currency = shipment.Currency
            });
        }
        db.Shipments.Add(shipment);
        // Trips planned when the boxes were added are replaced by this shipment
        await db.AssetMovements.Where(m => keys.Contains(m.AssetId) && m.Status == MovementStatus.Planned && m.ShipmentId == null).ExecuteDeleteAsync();
        Log(linkedEvent, "created", "Shipment", shipment.Id, $"Started shipment {shipment.Number} to {destination}");
        return shipment;
    });

    public sealed class Waybill
    {
        public string? FromCompany { get; set; }
        public string? FromAddress { get; set; }
        public string? FromPostcode { get; set; }
        public string? FromCity { get; set; }
        public string? FromCountry { get; set; }
        public string? FromContact { get; set; }
        public string? FromPhone { get; set; }
        public string? FromEmail { get; set; }
        public string? ToCompany { get; set; }
        public string? ToAddress { get; set; }
        public string? ToPostcode { get; set; }
        public string? ToCity { get; set; }
        public string? ToCountry { get; set; }
        public string? ToContact { get; set; }
        public string? ToPhone { get; set; }
        public string? ToEmail { get; set; }
        public string? Carrier { get; set; }
        public string? Service { get; set; }
        public DateOnly? CollectionDate { get; set; }
        public DateOnly? DeliverBy { get; set; }
        public string? Instructions { get; set; }
        public string? Reference { get; set; }
        public string? TrackingNumber { get; set; }
        public bool Customs { get; set; }
        public string? CustomsReason { get; set; }
        public string? CustomsDescription { get; set; }
        public decimal? CustomsValue { get; set; }
        public decimal? Cost { get; set; }
    }

    public sealed class ParcelFields
    {
        public string? Contents { get; set; }
        public double? WeightKg { get; set; }
        public string? Dimensions { get; set; }
    }

    public Task<string> UpdateAsync(string id, string action, Waybill form, Dictionary<string, ParcelFields> parcels, string? parcelId) => ChangeAsync(async () =>
    {
        var s = await db.Shipments.Include(x => x.Parcels).ThenInclude(p => p.Asset).FirstOrDefaultAsync(x => x.Id == id)
            ?? throw new UserError("This shipment no longer exists.");
        var rights = await Access.MapAsync(db, user);
        if (!MaterialsService.CanChangeEvent(s.EventId, user, rights) || s.Parcels.Any(p => !MaterialsService.CanChangeEvent(p.Asset?.EventId, user, rights)))
            throw new UserError("You do not have permission to change this shipment.");
        var canSeeCost = s.EventId is null || rights(s.EventId).Money;
        var now = DateTime.UtcNow;
        switch (action)
        {
            case "save":
            case "ready":
                if (s.Status != ShipmentStatus.Draft) throw new UserError("Only a draft waybill can be edited.");
                SaveWaybill(s, form, parcels, canSeeCost);
                if (action == "ready")
                {
                    var missing = Missing(s);
                    if (missing.Count > 0) throw new UserError($"Complete the waybill before printing. Missing: {string.Join(", ", missing)}.");
                    s.Status = ShipmentStatus.Ready;
                    s.WaybillAt = now;
                    foreach (var parcel in s.Parcels) { parcel.Status = MovementStatus.Booked; parcel.Carrier = s.Carrier; parcel.EtaDate = s.DeliverBy; }
                }
                break;
            case "reopen":
            case "remove":
            case "cancel":
                if (!Open(s.Status)) throw new UserError("The courier has already collected these boxes.");
                if (action == "cancel")
                {
                    db.AssetMovements.RemoveRange(s.Parcels);
                    db.Shipments.Remove(s);
                    Log(s.EventId, "deleted", "Shipment", id, $"Cancelled shipment {s.Number}");
                    return "Shipment cancelled.";
                }
                if (action == "remove")
                {
                    var parcel = s.Parcels.FirstOrDefault(p => p.Id == parcelId);
                    if (parcel is null || s.Parcels.Count < 2) throw new UserError("Cancel the shipment to remove its last box.");
                    db.AssetMovements.Remove(parcel);
                }
                s.Status = ShipmentStatus.Draft;
                s.WaybillAt = null;
                foreach (var parcel in s.Parcels) parcel.Status = MovementStatus.Planned;
                break;
            case "collect":
                if (s.Status != ShipmentStatus.Ready) throw new UserError("Make the waybill before marking boxes collected.");
                foreach (var parcel in s.Parcels)
                {
                    var box = parcel.Asset;
                    if (box is null || !Sendable.Contains(box.Status) || box.LocationName != s.FromName)
                        throw new UserError("A box is no longer available at the collection point.");
                    var target = Place(parcel)?.EventId;
                    box.Status = target is null && box.Status == AssetStatus.AtEvent ? AssetStatus.Returning : AssetStatus.InTransit;
                    box.EventId = target ?? box.EventId;
                    box.Contents = parcel.Contents;
                    box.LastSeenAt = now;
                    parcel.Status = MovementStatus.InTransit;
                    parcel.ShipDate = now;
                }
                s.Status = ShipmentStatus.InTransit;
                s.SentAt = now;
                goto case "tracking";
            case "tracking":
                if (s.Status is not (ShipmentStatus.InTransit or ShipmentStatus.Delivered))
                    throw new UserError("Tracking can be updated after collection.");
                s.TrackingNumber = Text(form.TrackingNumber, 120);
                if (canSeeCost && action == "tracking") s.Cost = Amount(form.Cost);
                foreach (var parcel in s.Parcels) parcel.TrackingNumber = s.TrackingNumber;
                break;
            default:
                throw new UserError("Choose a shipment action.");
        }
        s.UpdatedAt = now;
        Log(s.EventId, action == "collect" ? "shipped" : "updated", "Shipment", id, $"{Step(s.Status)} · {s.Number}");
        return action switch
        {
            "save" => "Waybill draft saved.", "ready" => "Waybill ready to print.", "collect" => "Boxes marked as collected.",
            "tracking" => "Tracking saved.", "remove" => "Box removed from the shipment.", _ => "Waybill reopened."
        };
    });

    private static decimal? Amount(decimal? amount)
    {
        if (amount is < 0 or > 999999999) throw new UserError("Enter a non-negative amount below one billion.");
        return amount;
    }

    private static DateTime? Date(DateOnly? date) => date?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static void SaveWaybill(Shipment s, Waybill f, Dictionary<string, ParcelFields> fields, bool canSeeCost)
    {
        s.FromCompany = Text(f.FromCompany); s.FromAddress = Text(f.FromAddress); s.FromPostcode = Text(f.FromPostcode);
        s.FromCity = Text(f.FromCity); s.FromCountry = Text(f.FromCountry); s.FromContact = Text(f.FromContact);
        s.FromPhone = Text(f.FromPhone); s.FromEmail = Text(f.FromEmail);
        s.ToCompany = Text(f.ToCompany); s.ToAddress = Text(f.ToAddress); s.ToPostcode = Text(f.ToPostcode);
        s.ToCity = Text(f.ToCity); s.ToCountry = Text(f.ToCountry); s.ToContact = Text(f.ToContact);
        s.ToPhone = Text(f.ToPhone); s.ToEmail = Text(f.ToEmail);
        s.Carrier = Text(f.Carrier); s.Service = Text(f.Service); s.CollectionDate = Date(f.CollectionDate); s.DeliverBy = Date(f.DeliverBy);
        if (s.DeliverBy < s.CollectionDate) throw new UserError("The delivery date must be on or after collection.");
        s.Instructions = Text(f.Instructions); s.Reference = Text(f.Reference); s.TrackingNumber = Text(f.TrackingNumber, 120);
        s.Customs = f.Customs || NeedsCustoms(s.FromCountry, s.ToCountry);
        s.CustomsReason = Text(f.CustomsReason); s.CustomsDescription = Text(f.CustomsDescription);
        if (canSeeCost) { s.Cost = Amount(f.Cost); s.CustomsValue = Amount(f.CustomsValue); }
        foreach (var p in s.Parcels)
        {
            if (fields.TryGetValue(p.Id, out var line))
            {
                if (line.WeightKg is { } w && (!double.IsFinite(w) || w <= 0 || w > 100000))
                    throw new UserError("Enter a weight greater than zero for each packed box.");
                p.Contents = Text(line.Contents); p.WeightKg = line.WeightKg; p.Dimensions = Text(line.Dimensions, 160);
            }
            if (Place(p) is { } place)
                p.Destination = JsonSerializer.Serialize(place with { City = s.ToCity, Country = s.ToCountry }, Json);
        }
    }

    private static List<string> Missing(Shipment s)
    {
        var required = new (string? Value, string Label)[]
        {
            (s.FromAddress, "sender address"), (s.FromCity, "sender city"), (s.FromCountry, "sender country"),
            (s.FromContact, "sender contact"), (s.FromPhone, "sender phone"),
            (s.ToAddress, "receiver address"), (s.ToCity, "receiver city"), (s.ToCountry, "receiver country"),
            (s.ToContact, "receiver contact"), (s.ToPhone, "receiver phone"), (s.Carrier, "courier"),
        };
        var missing = required.Where(x => x.Value is null).Select(x => x.Label).ToList();
        if (s.CollectionDate is null) missing.Add("collection date");
        if (s.Parcels.Any(p => p.WeightKg is null or <= 0)) missing.Add("packed weight for each box");
        if (s.Parcels.Any(p => p.Contents is null)) missing.Add("contents for each box");
        if (s.Customs)
        {
            if (s.CustomsReason is null) missing.Add("reason for export");
            if (s.CustomsDescription is null) missing.Add("customs description");
            if (s.CustomsValue is null) missing.Add("customs value");
        }
        return missing;
    }

    public Task<int> ArriveAsync(IReadOnlyCollection<string> ids, string? shipmentId, bool damaged, string? note) => ChangeAsync(async () =>
    {
        var keys = ids.Distinct().ToArray();
        if (keys.Length is 0 or > 100) throw new UserError("Choose the boxes that have arrived.");
        var rights = await Access.MapAsync(db, user);
        var boxes = await db.Assets.Include(a => a.Movements).Where(a => keys.Contains(a.Id)).ToListAsync();
        if (boxes.Count != keys.Length || boxes.Any(a => !MaterialsService.CanSeeEvent(a.EventId, rights)))
            throw new UserError("One or more of those boxes is unavailable.");
        var now = DateTime.UtcNow;
        var received = 0;
        var delivered = new List<AssetMovement>();
        foreach (var box in boxes.Where(a => Moving(a.Status)))
        {
            var movement = box.Movements.Where(p => p.Status is not (MovementStatus.Planned or MovementStatus.Booked))
                .OrderByDescending(p => p.ShipDate ?? p.CreatedAt).ThenByDescending(p => p.Id).FirstOrDefault();
            if (shipmentId is not null && movement?.ShipmentId != shipmentId)
                throw new UserError("A selected box is travelling on a different shipment.");
            if (!MaterialsService.CanSeeEvent(movement?.EventId, rights)) throw new UserError("You cannot confirm that box's arrival.");
            var place = Place(movement);
            if (place is null)
            {
                if (movement is null) throw new UserError($"No destination is logged for {box.AssetTag}.");
                var eventId = box.Status == AssetStatus.Returning ? null : movement.EventId ?? box.EventId;
                var e = eventId is null ? null : await db.Events.AsNoTracking().Include(x => x.Venue).FirstOrDefaultAsync(x => x.Id == eventId);
                var known = await db.Assets.AsNoTracking().Where(a => a.LocationName == movement.ToLocation && a.Id != box.Id &&
                    a.Status != AssetStatus.InTransit && a.Status != AssetStatus.Returning).ToListAsync();
                var pin = known.FirstOrDefault(a => MaterialsService.CanSeeEvent(a.EventId, rights));
                place = new(movement.ToLocation, pin?.City ?? e?.Venue?.City ?? e?.City, pin?.Country ?? e?.Venue?.Country ?? e?.Country,
                    pin?.Lat ?? e?.Venue?.Lat, pin?.Lng ?? e?.Venue?.Lng, eventId);
            }
            if (!MaterialsService.CanSeeEvent(place.EventId, rights)) throw new UserError("You cannot confirm arrival at that event.");
            box.Status = place.EventId is null ? AssetStatus.InStorage : AssetStatus.AtEvent;
            box.EventId = place.EventId; box.LocationName = place.LocationName; box.City = place.City; box.Country = place.Country;
            box.Lat = place.Lat; box.Lng = place.Lng; box.LastSeenAt = now;
            var arrivalNote = Text(note);
            if (damaged) box.Condition = arrivalNote is null ? "Arrived damaged" : $"Arrived damaged · {arrivalNote}";
            if (movement is not null && movement.Status is MovementStatus.InTransit or MovementStatus.Delayed or MovementStatus.CustomsHold)
            {
                movement.Status = MovementStatus.Delivered; movement.DeliveredAt = now;
                movement.Notes = string.Join(" · ", new[] { movement.Notes, $"Arrival confirmed by {user.Name}", damaged ? "Damaged" : null, arrivalNote }.OfType<string>());
                delivered.Add(movement);
            }
            Log(movement?.EventId ?? place.EventId, "received", "Asset", box.Id, $"{box.AssetTag} arrived at {place.LocationName}");
            received++;
        }
        var deliveredIds = delivered.Select(p => p.Id).ToArray();
        foreach (var id in delivered.Select(p => p.ShipmentId).OfType<string>().Distinct())
        {
            var pending = await db.AssetMovements.AnyAsync(p => p.ShipmentId == id && p.Status != MovementStatus.Delivered && !deliveredIds.Contains(p.Id));
            var shipment = pending ? null : await db.Shipments.FindAsync(id);
            if (shipment?.Status != ShipmentStatus.InTransit) continue;
            shipment.Status = ShipmentStatus.Delivered; shipment.DeliveredAt = now; shipment.UpdatedAt = now;
            Log(shipment.EventId, "received", "Shipment", shipment.Id, $"All boxes arrived · {shipment.Number}");
        }
        return received;
    });
}
