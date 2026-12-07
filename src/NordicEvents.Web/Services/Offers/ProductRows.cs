using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Services.Offers;

// The Products list (standard VMS prices before VAT, no discounts) and the rows a "Product offers" sheet prints from it
public static class ProductRows
{
    // Standard is in Currency (the product's); EventPrice in EventCurrency when given (an event offer is priced in the event's currency)
    public sealed record Row(string ProductId, string Company, string Product, string? Size, string? Type, decimal Standard, decimal EventPrice, string Currency, bool Typed,
        string? EventCurrency = null, string? Code = null);

    // The company a product is listed under: its manufacturer, else its Nordic brand
    public static string Company(Product p) => p.Manufacturer is { Length: > 0 } m ? m : p.Brand?.Name ?? "Other";

    // Every product for sale, by company then name
    public static async Task<List<Product>> AllAsync(AppDb db) =>
        (await db.Products.AsNoTracking().Include(p => p.Brand).Where(p => p.Active).ToListAsync())
            .OrderBy(Company, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Size).ToList();

    // The picked products still for sale, with the sheet's discount (or typed price) applied.
    // Companies named in LeadManufacturers come first, in that order; the rest A-Z.
    public static async Task<List<Row>> LoadAsync(AppDb db, OfferSheetContent c)
    {
        var ids = c.Items.Select(i => i.ProductId).OfType<string>().ToList();
        if (ids.Count == 0) return [];
        var products = await db.Products.AsNoTracking().Include(p => p.Brand).Where(p => p.Active && ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        return Order(c.Items.Where(i => i.ProductId is not null && products.ContainsKey(i.ProductId)).Select(i =>
        {
            var p = products[i.ProductId!];
            return new Row(p.Id, Company(p), p.Name, p.Size, p.Category, p.ListPrice, c.EventPrice(p.ListPrice, i), p.Currency, i.Price is not null);
        }), c.LeadManufacturers);
    }

    // A sheet made from the event's offers: every offer on the event's Pricing & orders tab, with its event price and code
    public static async Task<List<Row>> FromEventAsync(AppDb db, Event e, OfferSheetContent c)
    {
        var offers = await db.Offers.AsNoTracking().Include(o => o.Product).ThenInclude(p => p!.Brand)
            .Where(o => o.EventId == e.Id && o.Product != null).ToListAsync();
        return Order(offers.Select(o => new Row(o.ProductId, Company(o.Product!), o.Product!.Name, o.Product.Size, o.Product.Category,
            o.Product.ListPrice, o.EventPrice, o.Product.Currency, true, e.Currency, o.PromoCode)), c.LeadManufacturers);
    }

    public static List<Row> Order(IEnumerable<Row> rows, IReadOnlyList<string> lead)
    {
        int Lead(string company)
        {
            var i = lead.ToList().FindIndex(x => x.Equals(company, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? int.MaxValue : i;
        }
        return rows.OrderBy(r => Lead(r.Company)).ThenBy(r => r.Company, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Product, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Size).ToList();
    }

    // {count} {pct} {event} in the sheet's text
    public static string? Fill(string? text, OfferSheetContent c, Event e, int count) =>
        text?.Replace("{count}", count.ToString()).Replace("{pct}", c.Discount.ToString()).Replace("{event}", e.Name);
}
