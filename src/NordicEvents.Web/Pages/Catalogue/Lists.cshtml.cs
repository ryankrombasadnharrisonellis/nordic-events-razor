using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;

namespace NordicEvents.Web.Pages.Catalogue;

// Printable lists (Node: CatalogueLists.jsx + GET /catalogue-lists): put catalogue items into a named list, print it
// and tick everything off. Items are added from the catalogue in list mode (/catalogue?list=<id>).
public class ListsModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public sealed record Row(CatalogueList List, int Items, int Pieces, int Checked);
    public List<Row> All { get; private set; } = [];
    public List<Row> Rows { get; private set; } = [];
    public bool CanEdit => CatalogueShared.MayEdit(Me);

    public async Task OnGetAsync()
    {
        All = (await Db.CatalogueLists.AsNoTracking().Include(l => l.Event).Include(l => l.CreatedBy).OrderByDescending(l => l.UpdatedAt)
            .Select(l => new { l, n = l.Items.Count, p = l.Items.Sum(i => i.Quantity), c = l.Items.Count(i => i.Checked) }).ToListAsync())
            .Select(x => new Row(x.l, x.n, x.p, x.c)).ToList();
        var q = (Q ?? "").Trim();
        Rows = All.Where(r => q.Length == 0 || $"{r.List.Name} {r.List.Event?.Name} {r.List.CreatedBy?.Name}".Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
