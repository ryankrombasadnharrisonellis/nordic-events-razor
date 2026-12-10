using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Services;
using NordicEvents.Web.Security;


namespace NordicEvents.Web.Pages.Catalogue;

// One catalogue item (Node: the catalogue's item drawer + GET /catalogue/:id): pictures, details, stock, the events
// that have it, other versions of the design, history. Items, codes, stock counts and design requests are kept in the
// Design & Marketing Hub, so nothing about the item itself is changed here.
public class ItemModel(AppDb db, MaterialsService materials) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Plan { get; set; }
    [BindProperty(SupportsGet = true)] public int Side { get; set; }

    [BindProperty(SupportsGet = true, Name = "back")] public string? ReturnTo { get; set; }

    public CatalogueItem Item { get; private set; } = null!;
    public sealed record OnEvent(EventKitItem Row, Event Event);
    public List<OnEvent> Events { get; private set; } = [];
    public List<CatalogueItem> Versions { get; private set; } = [];
    public List<StockMovement> History { get; private set; } = [];
    public List<BoxShipping.Whereabouts> InBoxes { get; private set; } = [];
    public int PackedTotal { get; private set; }
    public bool Trackable => BoxShipping.CanPackItem(Item);
    public Event? PlanEvent { get; private set; }
    public bool MadeForEventVisible { get; private set; }
    public bool HasStock => Item.Kind is MaterialKind.Stock or MaterialKind.Consumable;
    public string Back =>
        ReturnTo is { } path && path.StartsWith("/catalogue?", StringComparison.Ordinal) && Url.IsLocalUrl(path) && !path.Contains('#')
            ? path
            : QueryHelpers.AddQueryString("/catalogue", new Dictionary<string, string?> { ["plan"] = PlanEvent?.Id });

    public string ItemUrl(string id, int side = 0, string? handler = null) =>
        QueryHelpers.AddQueryString($"/catalogue/{id}", new Dictionary<string, string?>
        {
            ["plan"] = PlanEvent?.Id, ["back"] = ReturnTo is not null ? Back : null,
            ["side"] = side == 1 ? "1" : null, ["handler"] = handler
        });

    private IActionResult ReturnWithConfirmation(string message)
    {
        TempData["CatalogueItem"] = Item.Id;
        TempData["CatalogueAdded"] = message + ".";
        return LocalRedirect(Back + "#item-" + Uri.EscapeDataString(Item.Id));
    }

    private async Task<bool> LoadAsync()
    {
        var item = await Db.CatalogueItems.AsNoTracking().Include(c => c.MadeForEvent).FirstOrDefaultAsync(c => c.Id == Id);
        if (item is null) return false;
        Item = item;
        PlanEvent = await CatalogueShared.PlanEventAsync(Db, Me, Plan);
        return true;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync()) return NotFound();
        var rights = await Access.MapAsync(Db, Me);
        MadeForEventVisible = MaterialsService.CanSeeEvent(Item.MadeForEventId, rights);
        Events = (await (from k in Db.Kit join e in Db.Events on k.EventId equals e.Id where k.CatalogueItemId == Item.Id orderby e.StartDate descending select new OnEvent(k, e))
            .AsNoTracking().ToListAsync()).Where(row => MaterialsService.CanSeeEvent(row.Event.Id, rights)).Take(12).ToList();
        if (Item.DesignId is not null) Versions = await Db.CatalogueItems.AsNoTracking().Where(c => c.DesignId == Item.DesignId && c.Id != Item.Id).ToListAsync();
        if (Trackable || await Db.BoxItems.AnyAsync(b => b.CatalogueItemId == Item.Id))
        {
            InBoxes = await BoxShipping.WhereaboutsAsync(Db, Item.Id, rights);
            PackedTotal = await Db.BoxItems.Where(b => b.CatalogueItemId == Item.Id).SumAsync(b => (int?)b.Quantity) ?? 0;
        }
        History = (await Db.StockMovements.AsNoTracking().Include(m => m.Event).Include(m => m.User).Where(m => m.CatalogueItemId == Item.Id)
            .OrderByDescending(m => m.CreatedAt).ToListAsync()).Where(row => MaterialsService.CanSeeEvent(row.EventId, rights)).Take(25).ToList();
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync(int quantity)
    {
        if (!await LoadAsync()) return NotFound();
        if (PlanEvent is null) return StatusCode(StatusCodes.Status403Forbidden);
        try { return ReturnWithConfirmation(await materials.AddFromCatalogueAsync(PlanEvent.Id, Item.Id, quantity, null, false, false, Me)); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect(ItemUrl(Id, Side)); }
    }
}
