using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Pricing;

public class IndexModel(AppDb db, IConfiguration configuration) : AppPage(db)
{
    public sealed record Row(string Name, string Manufacturer, string? Size, decimal List, string Currency, string? Category,
        decimal? Offer = null, string? OfferCurrency = null, string? Code = null, bool IncludesStockVat = false);
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Manufacturer { get; set; }
    [BindProperty(SupportsGet = true)] public string? ListId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Template { get; set; }
    [BindProperty(SupportsGet = true)] public string? SheetTitle { get; set; }
    [BindProperty(SupportsGet = true)] public string? Accent { get; set; }
    [BindProperty(SupportsGet = true)] public bool ConfirmVat { get; set; }
    public static readonly (string Key, string Label)[] Templates =
        [("all", "All products"), ("supplements", "Supplements"), ("dna", "DNA kits"), ("packages", "Test packages")];
    public string TemplateTitle => Templates.FirstOrDefault(x => x.Key == Template).Label ?? "Product price list";
    public string ProductHeading => Template switch { "dna" => "DNA kit", "packages" => "Test or package", _ => "Product" };
    public bool ShowsSize => Template is "all" or "supplements";
    public Event? Event { get; private set; }
    public PriceList? SelectedList { get; private set; }
    public List<PriceList> Lists { get; private set; } = [];
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public int TotalProducts { get; private set; }
    public string? OrderUrl { get; private set; }
    public IReadOnlyList<string> Manufacturers { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string? eventId)
    {
        IEnumerable<Row> rows;
        if (eventId is null)
        {
            Lists = await Db.Set<PriceList>().AsNoTracking().OrderBy(l => l.Name).ToListAsync();
            SelectedList = Lists.FirstOrDefault(l => l.Id == ListId) ?? Lists.FirstOrDefault();
            var active = Db.Products.AsNoTracking().Include(p => p.Brand).Where(p => p.Active);
            if (SelectedList is null)
                rows = (await active.ToListAsync()).Select(p => ToRow(p, p.ListPrice, p.Currency));
            else
            {
                var entries = await (from p in active join i in Db.Set<PriceListItem>().AsNoTracking() on p.Id equals i.ProductId
                                     where i.PriceListId == SelectedList.Id select new { Product = p, i.Price }).ToListAsync();
                rows = entries.Select(x => ToRow(x.Product, x.Price, SelectedList.Currency));
            }
        }
        else
        {
            Event = await Db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId);
            if (Event is null) return NotFound();
            var rights = await Access.ForEventAsync(Db, Me, Event.Id);
            if (!rights.Money || !rights.Sees("sales")) return StatusCode(403);
            var orderUrl = configuration[$"Pricing:OrderUrls:{Event.Slug}"];
            if (orderUrl is { Length: > 0 and <= 1024 } && Uri.TryCreate(orderUrl, UriKind.Absolute, out var url)
                && url.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(url.UserInfo))
                OrderUrl = url.AbsoluteUri;
            var merged = new Dictionary<string, Row>();
            if (rights.Sees("kit"))
            {
                var stock = await Db.StockLines.AsNoTracking().Include(s => s.Product).ThenInclude(p => p!.Brand)
                    .Where(s => s.EventId == Event.Id).OrderBy(s => s.Id).ToListAsync();
                foreach (var item in stock)
                {
                    if (item.Product is not { } p) continue;
                    var price = PlanCalculator.StockCalc(item, Event);
                    merged[p.Id] = ToRow(p, (decimal)price.PriceInclVat, p.Currency) with { Offer = (decimal)price.EventPrice, OfferCurrency = p.Currency, IncludesStockVat = true };
                }
            }
            var offers = await Db.Offers.AsNoTracking().Include(o => o.Product).ThenInclude(p => p!.Brand)
                .Where(o => o.EventId == Event.Id).ToListAsync();
            foreach (var o in offers)
            {
                if (o.Product is not { } p) continue;
                merged[p.Id] = (merged.GetValueOrDefault(p.Id) ?? ToRow(p, p.ListPrice, p.Currency)) with
                    { Offer = o.EventPrice, OfferCurrency = Event.Currency, Code = o.PromoCode, IncludesStockVat = false };
            }
            rows = merged.Values;
        }
        Template = Templates.Any(t => t.Key == Template) ? Template : "all";
        SheetTitle = string.IsNullOrWhiteSpace(SheetTitle) ? null : SheetTitle.Trim()[..Math.Min(100, SheetTitle.Trim().Length)];
        var available = rows.Where(row => Template == "all" || FormatOf(row.Category) == Template).ToList();
        TotalProducts = available.Count;
        Manufacturers = available.Select(x => x.Manufacturer).Where(s => s.Length > 0).Distinct().Order().ToList();
        if (!Manufacturers.Contains(Manufacturer)) Manufacturer = null;
        var q = Q?.Trim();
        Rows = available.Where(x => Manufacturer is null || x.Manufacturer == Manufacturer)
            .Where(x => string.IsNullOrEmpty(q) || $"{x.Manufacturer} {x.Name} {x.Size}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Manufacturer).ThenBy(x => x.Name).ToList();
        return Page();
    }

    private static Row ToRow(Product p, decimal price, string currency) =>
        new(p.Name, p.Manufacturer ?? p.Brand?.Name ?? "", p.Size, price, currency, p.Category);

    private static string? FormatOf(string? category) => category?.Trim().ToLowerInvariant() switch
    {
        "supplement" or "supplements" => "supplements",
        "genetic test" or "dna" or "dna kit" or "dna kits" => "dna",
        "functional test" or "test package" or "package" or "packages" or "test packages" => "packages",
        _ => null
    };
}
