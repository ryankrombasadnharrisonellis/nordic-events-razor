using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Services;
using NordicEvents.Web.Security;


namespace NordicEvents.Web.Pages.Catalogue;

// One catalogue item (Node: the catalogue's item drawer + GET /catalogue/:id): pictures, details, stock (recount and
// move, logged as stock movements), the events that have it, other versions of the design, design requests, history.
public class ItemModel(AppDb db, MaterialsService materials) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Plan { get; set; }
    [BindProperty(SupportsGet = true)] public string? List { get; set; }
    [BindProperty(SupportsGet = true)] public int Side { get; set; }

    [BindProperty(SupportsGet = true, Name = "back")] public string? ReturnTo { get; set; }

    public CatalogueItem Item { get; private set; } = null!;
    public sealed record OnEvent(EventKitItem Row, Event Event);
    public List<OnEvent> Events { get; private set; } = [];
    public List<CatalogueItem> Versions { get; private set; } = [];
    public List<DesignJob> Jobs { get; private set; } = [];
    public string[] StoragePlaces { get; private set; } = [];
    public List<StockMovement> History { get; private set; } = [];
    public List<BoxShipping.Whereabouts> InBoxes { get; private set; } = [];
    public int PackedTotal { get; private set; }
    public bool Trackable => BoxShipping.CanPackItem(Item);
    public Event? PlanEvent { get; private set; }
    public CatalogueList? ListBeingMade { get; private set; }
    public bool CanEdit => CatalogueShared.MayEdit(Me);
    public bool MadeForEventVisible { get; private set; }
    public bool HasStock => Item.Kind is MaterialKind.Stock or MaterialKind.Consumable;
    public string Back =>
        ReturnTo is { } path && path.StartsWith("/catalogue?", StringComparison.Ordinal) && Url.IsLocalUrl(path) && !path.Contains('#')
            ? path
            : QueryHelpers.AddQueryString("/catalogue", new Dictionary<string, string?> { ["plan"] = PlanEvent?.Id, ["list"] = ListBeingMade?.Id });

    public string ItemUrl(string id, int side = 0, string? handler = null) =>
        QueryHelpers.AddQueryString($"/catalogue/{id}", new Dictionary<string, string?>
        {
            ["plan"] = PlanEvent?.Id, ["list"] = ListBeingMade?.Id, ["back"] = ReturnTo is not null ? Back : null,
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
        if (CanEdit && !string.IsNullOrEmpty(List)) ListBeingMade = await Db.CatalogueLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == List);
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
        Jobs = (await Db.DesignJobs.AsNoTracking().Include(j => j.Event).Where(j => j.CatalogueItemId == Item.Id).OrderByDescending(j => j.CreatedAt).ToListAsync())
            .Where(j => MaterialsService.CanSeeEvent(j.EventId, rights)).ToList();
        if (CanEdit && HasStock)
        {
            var recorded = await Db.CatalogueItems.AsNoTracking()
                .Where(x => x.Active && x.StoredAt != null && (x.Kind == MaterialKind.Stock || x.Kind == MaterialKind.Consumable))
                .Select(x => x.StoredAt!).Distinct().ToListAsync();
            StoragePlaces = CatalogueRules.Places.Concat(recorded.Where(p => !string.IsNullOrWhiteSpace(p) &&
                    !p.Equals("Artwork only", StringComparison.OrdinalIgnoreCase) && !p.Equals("To confirm", StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        if (Trackable || await Db.BoxItems.AnyAsync(b => b.CatalogueItemId == Item.Id))
        {
            InBoxes = await BoxShipping.WhereaboutsAsync(Db, Item.Id, rights);
            PackedTotal = await Db.BoxItems.Where(b => b.CatalogueItemId == Item.Id).SumAsync(b => (int?)b.Quantity) ?? 0;
        }
        History = (await Db.StockMovements.AsNoTracking().Include(m => m.Event).Include(m => m.User).Where(m => m.CatalogueItemId == Item.Id)
            .OrderByDescending(m => m.CreatedAt).ToListAsync()).Where(row => MaterialsService.CanSeeEvent(row.EventId, rights)).Take(25).ToList();
        return Page();
    }

    // Recount or move stock: one stock movement each, and a recount that leaves a coming event short is refused
    public async Task<IActionResult> OnPostStockAsync(int? stockOnHand, string? storedAt, string? newLocation, string? note)
    {
        if (!CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
        if (!await LoadAsync()) return NotFound();
        if (!HasStock) return BadRequest();
        var back = ItemUrl(Id, Side) + "#stock";
        var destination = string.IsNullOrWhiteSpace(newLocation) ? storedAt?.Trim() : newLocation.Trim();
        if (!ModelState.IsValid || (stockOnHand is null && string.IsNullOrEmpty(destination)) || destination?.Length > 300)
        {
            TempData["Problem"] = "Enter a whole stock count or choose a destination.";
            return Redirect(back);
        }
        try { Flash(await CatalogueService.ChangeStockAsync(Db, Me, Id, stockOnHand, string.IsNullOrEmpty(destination) ? null : destination, note)); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; }
        catch (KeyNotFoundException) { return NotFound(); }
        return Redirect(back);
    }

    public async Task<IActionResult> OnPostAddAsync(int quantity)
    {
        if (!await LoadAsync()) return NotFound();
        if (PlanEvent is null) return StatusCode(StatusCodes.Status403Forbidden);
        try { return ReturnWithConfirmation(await materials.AddFromCatalogueAsync(PlanEvent.Id, Item.Id, quantity, null, false, false, Me)); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect(ItemUrl(Id, Side)); }
    }

    public async Task<IActionResult> OnPostAddToListAsync(int quantity)
    {
        if (!await LoadAsync()) return NotFound();
        if (ListBeingMade is null) return StatusCode(StatusCodes.Status403Forbidden);
        try { return ReturnWithConfirmation(await CatalogueShared.AddToListAsync(Db, Me, ListBeingMade.Id, Item.Id, quantity)); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect(ItemUrl(Id, Side)); }
    }
}
