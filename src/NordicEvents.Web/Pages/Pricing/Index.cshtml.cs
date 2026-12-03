using Microsoft.AspNetCore.Mvc;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Offers;

namespace NordicEvents.Web.Pages.Pricing;

// Products: every product for sale with its standard Nordic VMS price (before VAT, no discounts), by company.
// Offer sheets are made from this list (Offer sheets tab); prices change in VMS, not here.
public class IndexModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Company { get; set; }
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    public List<Product> All { get; private set; } = [];
    public List<IGrouping<string, Product>> Groups { get; private set; } = [];
    public List<string> Companies { get; private set; } = [];
    public List<(string Type, int Count)> Types { get; private set; } = [];
    public int Shown { get; private set; }
    public bool CanMakeOffers => Access.CanEdit(Me.Role);
    public bool Filtered => Q is not null || Company is not null || Type is not null;

    // The type chips: the product's category in plain words ("Supplement" → "Supplements")
    public static string TypeName(string? category) => category is { Length: > 0 } c ? c.EndsWith('s') ? c : c + "s" : "Other";

    public async Task OnGetAsync()
    {
        All = await ProductRows.AllAsync(Db);
        Companies = All.Select(ProductRows.Company).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Types = All.GroupBy(p => TypeName(p.Category)).Select(g => (g.Key, g.Count())).OrderBy(t => t.Key).ToList();
        if (!Companies.Contains(Company ?? "")) Company = null;
        if (Types.All(t => t.Type != Type)) Type = null;
        Q = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();
        var words = Q?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var rows = All.Where(p => Company is null || ProductRows.Company(p) == Company)
            .Where(p => Type is null || TypeName(p.Category) == Type)
            .Where(p => words.All(w => $"{ProductRows.Company(p)} {p.Name} {p.Size} {p.Sku} {p.Category}".Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Shown = rows.Count;
        Groups = rows.GroupBy(ProductRows.Company).ToList();
    }

    public string Link(string? company = null, string? type = null, bool keepCompany = true, bool keepType = true)
    {
        var c = keepCompany ? company ?? Company : company;
        var t = keepType ? type ?? Type : type;
        var parts = new List<string>();
        if (Q is not null) parts.Add($"q={Uri.EscapeDataString(Q)}");
        if (c is not null) parts.Add($"company={Uri.EscapeDataString(c)}");
        if (t is not null) parts.Add($"type={Uri.EscapeDataString(t)}");
        return "/pricing" + (parts.Count > 0 ? "?" + string.Join("&", parts) : "");
    }
}
