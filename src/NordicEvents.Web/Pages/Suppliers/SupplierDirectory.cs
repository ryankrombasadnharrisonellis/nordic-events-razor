using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Suppliers;

// Suppliers & venues (the Node app's server/routes/directory.js): who may change them, the form fields, spend per currency.
public static class SupplierDirectory
{
    public static readonly string[] Categories = ["Catering", "AV & tech", "Print", "Logistics", "Hotel", "Venue", "Photography & video", "Furniture & stands", "Staffing", "Gifts & merchandise", "Other"];
    public static bool IsCarrier(Supplier supplier) =>
        supplier.Category?.Trim().ToLowerInvariant() is "logistics" or "shipping" or "courier" or "carrier" or "freight";

    public static bool CanEditSuppliers(CurrentUser me) => me.Role is Role.Admin or Role.EventManager or Role.Finance;
    public static bool CanEditVenues(CurrentUser me) => me.Role is Role.Admin or Role.EventManager;
    public static bool SeesMoney(CurrentUser me) => me.Role is Role.Admin or Role.EventManager or Role.Finance;

    public static readonly Field[] SupplierFields =
    [
        new() { Name = "name", Label = "Name", Required = true, Wide = true },
        new() { Name = "category", Label = "Kind of supplier", Required = true, NoEmpty = true, Options = Categories.Select(c => new Opt(c, c)).ToArray() },
        new() { Name = "preferred", Label = "Preferred", Type = FieldType.Bool, CheckLabel = "Use this one first" },
        new() { Name = "services", Label = "What we use them for", Wide = true, Placeholder = "e.g. Roll-ups and posters, same-week print" },
        new() { Name = "contactName", Label = "Contact person" },
        new() { Name = "email", Label = "Email" },
        new() { Name = "phone", Label = "Phone" },
        new() { Name = "website", Label = "Website", Placeholder = "e.g. printhub.co.uk" },
        new() { Name = "city", Label = "City" },
        new() { Name = "country", Label = "Country", Suggestions = EventOptions.Countries.Keys.ToArray() },
        new() { Name = "rating", Label = "How well they worked for us", Type = FieldType.Int, Placeholder = "Not rated", Options = SimpleForm.Ratings },
        new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true, Placeholder = "Lead times, account numbers, what went well or badly…" },
    ];

    public static readonly Field[] VenueFields =
    [
        new() { Name = "name", Label = "Name", Required = true, Wide = true },
        new() { Name = "address", Label = "Address", Wide = true },
        new() { Name = "city", Label = "City", Required = true },
        new() { Name = "postcode", Label = "Postcode" },
        new() { Name = "country", Label = "Country", Required = true, Suggestions = EventOptions.Countries.Keys.ToArray() },
        new() { Name = "capacity", Label = "Most people it holds", Type = FieldType.Int },
        new() { Name = "website", Label = "Website" },
        new() { Name = "rating", Label = "How well it worked for us", Type = FieldType.Int, Placeholder = "Not rated", Options = SimpleForm.Ratings },
        new() { Name = "contactName", Label = "Contact person" },
        new() { Name = "contactEmail", Label = "Contact email" },
        new() { Name = "contactPhone", Label = "Contact phone" },
        new() { Name = "loadingInfo", Label = "Deliveries & loading", Type = FieldType.Textarea, Wide = true, Placeholder = "Loading bay, opening hours, where couriers drop off" },
        new() { Name = "wifiInfo", Label = "Wifi", Placeholder = "Network and password, or who to ask" },
        new() { Name = "lat", Label = "Latitude", Type = FieldType.Float, Step = "any", Hint = "For the map - optional" },
        new() { Name = "lng", Label = "Longitude", Type = FieldType.Float, Step = "any" },
        new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
    ];

    // Spend per currency (budget lines keep their own currency): "£1,200 + €300"
    public static string SpendText(IReadOnlyDictionary<string, decimal> spend) =>
        string.Join(" + ", spend.Where(kv => kv.Value != 0).Select(kv => Fmt.Money(kv.Value, kv.Key)));

    public sealed record EventUse(Event Event, List<CateringOrder> Catering, List<BudgetLine> Lines, bool Money)
    {
        public Dictionary<string, decimal> Planned => Money ? Catering.GroupBy(c => c.Currency).Select(g => (g.Key, g.Sum(c => c.TotalCost ?? 0)))
            .Concat(Lines.GroupBy(l => l.Currency).Select(g => (g.Key, g.Sum(l => l.Planned))))
            .GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.Sum(x => x.Item2)) : [];
        public Dictionary<string, decimal> Actual => Money ? Lines.Where(l => l.Actual is not null).GroupBy(l => l.Currency).ToDictionary(g => g.Key, g => g.Sum(l => l.Actual!.Value)) : [];
    }

    // Everything we did with each supplier, event by event; money only where this person may see it on that event
    public static async Task<Dictionary<string, List<EventUse>>> UsesAsync(AppDb db, CurrentUser me, IReadOnlyCollection<string>? supplierIds = null)
    {
        var rights = await Access.MapAsync(db, me);
        var catering = await db.Catering.AsNoTracking().Where(c => c.SupplierId != null && (supplierIds == null || supplierIds.Contains(c.SupplierId))).ToListAsync();
        var lines = await db.BudgetLines.AsNoTracking().Where(b => b.SupplierId != null && (supplierIds == null || supplierIds.Contains(b.SupplierId))).ToListAsync();
        var eventIds = catering.Select(c => c.EventId).Concat(lines.Select(l => l.EventId)).Distinct().ToList();
        var events = await db.Events.AsNoTracking().Where(e => eventIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id);
        var seesMoney = SeesMoney(me);
        return catering.Select(c => (c.SupplierId!, c.EventId)).Concat(lines.Select(l => (l.SupplierId!, l.EventId))).Distinct()
            .GroupBy(x => x.Item1)
            .ToDictionary(g => g.Key, g => g.Select(x => new EventUse(events[x.EventId], catering.Where(c => c.SupplierId == g.Key && c.EventId == x.EventId).ToList(),
                lines.Where(l => l.SupplierId == g.Key && l.EventId == x.EventId).ToList(), seesMoney && rights(x.EventId).Money)).OrderByDescending(u => u.Event.StartDate).ToList());
    }

    public static Dictionary<string, decimal> Sum(IEnumerable<Dictionary<string, decimal>> parts) =>
        parts.SelectMany(p => p).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
}
