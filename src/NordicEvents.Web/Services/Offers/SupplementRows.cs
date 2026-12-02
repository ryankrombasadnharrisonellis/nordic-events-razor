using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Planning;

namespace NordicEvents.Web.Services.Offers;

// The supplement sheet's rows: the event's "Supplements at the event", priced the same way as the event's stock
// (RRP incl. the event's stock VAT, event price = RRP less the event discount; PlanCalculator.StockCalc)
public static class SupplementRows
{
    public sealed record Row(string Manufacturer, string Product, string? Size, decimal Rrp, decimal EventPrice, string Currency);

    public static async Task<List<Row>> LoadAsync(AppDb db, Event e, IReadOnlyList<string> leadManufacturers)
    {
        var lines = await db.StockLines.AsNoTracking().Include(s => s.Product).ThenInclude(p => p!.Brand)
            .Where(s => s.EventId == e.Id && s.Product != null).ToListAsync();
        int Lead(string m)
        {
            var i = leadManufacturers.ToList().FindIndex(x => x.Equals(m, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? int.MaxValue : i;
        }
        return lines.Select(s =>
            {
                var price = PlanCalculator.StockCalc(s, e);
                var p = s.Product!;
                return new Row(p.Manufacturer ?? p.Brand?.Name ?? "", p.Name, p.Size, Math.Round((decimal)price.PriceInclVat, 2), Math.Round((decimal)price.EventPrice, 2), p.Currency);
            })
            .DistinctBy(r => (r.Manufacturer, r.Product, r.Size))
            .OrderBy(r => Lead(r.Manufacturer)).ThenBy(r => r.Manufacturer).ThenBy(r => r.Product).ThenBy(r => r.Size).ToList();
    }

    // "*Incl. 25% Danish VAT. Event prices are 30% off RRP and valid at the Nordic Conference Copenhagen only."
    public static string? Footnote(string? text, Event e, int count)
    {
        if (text is null) return null;
        var vat = (e.StockVatRate ?? e.VatRate) * 100;
        var pct = (e.StockDiscount ?? 0) * 100;
        return text.Replace("{vat}", vat.ToString("0.#")).Replace("{pct}", pct.ToString("0.#")).Replace("{count}", count.ToString())
            .Replace("{country}", Adjective(e.Country)).Replace("{event}", e.Name);
    }

    private static string Adjective(string? country) => country switch
    {
        "Denmark" => "Danish", "United Kingdom" => "UK", "Sweden" => "Swedish", "Norway" => "Norwegian", "Finland" => "Finnish",
        "Germany" => "German", "Netherlands" => "Dutch", "Ireland" => "Irish", "Switzerland" => "Swiss", "France" => "French",
        "Spain" => "Spanish", "Italy" => "Italian", "Portugal" => "Portuguese", "Belgium" => "Belgian", "Austria" => "Austrian",
        null or "" => "local", _ => country,
    };
}
