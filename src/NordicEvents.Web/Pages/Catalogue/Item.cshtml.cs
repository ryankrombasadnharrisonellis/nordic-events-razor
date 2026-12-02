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
    public Event? PlanEvent { get; private set; }
    public CatalogueList? ListBeingMade { get; private set; }
    public bool CanEdit => CatalogueShared.MayEdit(Me);
    public string Back =>
        ReturnTo is { } path && path.StartsWith("/catalogue?", StringComparison.Ordinal) && Url.IsLocalUrl(path) && !path.Contains('#')
            ? path
            : QueryHelpers.AddQueryString("/catalogue", new Dictionary<string, string?> { ["plan"] = PlanEvent?.Id, ["list"] = ListBeingMade?.Id });

    public string Here => QueryHelpers.AddQueryString($"/catalogue/{Id}", new Dictionary<string, string?>
    {
        ["plan"] = PlanEvent?.Id, ["list"] = ListBeingMade?.Id, ["back"] = ReturnTo is not null ? Back : null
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
        Events = await (from k in Db.Kit join e in Db.Events on k.EventId equals e.Id where k.CatalogueItemId == Item.Id orderby e.StartDate descending select new OnEvent(k, e))
            .AsNoTracking().Take(12).ToListAsync();
        if (Item.DesignId is not null) Versions = await Db.CatalogueItems.AsNoTracking().Where(c => c.DesignId == Item.DesignId && c.Id != Item.Id).ToListAsync();
        var rights = await Access.MapAsync(Db, Me);
        Jobs = (await Db.DesignJobs.AsNoTracking().Where(j => j.CatalogueItemId == Item.Id).OrderByDescending(j => j.CreatedAt).ToListAsync())
            .Where(j => MaterialsService.CanSeeEvent(j.EventId, rights)).ToList();
        if (CanEdit && Item.Kind is (MaterialKind.Stock or MaterialKind.Consumable))
        {
            var recorded = await Db.CatalogueItems.AsNoTracking()
                .Where(x => x.StoredAt != null && x.Kind == MaterialKind.Stock).Select(x => x.StoredAt!).Distinct().ToListAsync();
            StoragePlaces = CatalogueRules.Places.Concat(recorded.Where(p => !string.IsNullOrWhiteSpace(p) &&
                    !p.Equals("Artwork only", StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        History = await Db.StockMovements.AsNoTracking().Include(m => m.Event).Include(m => m.User).Where(m => m.CatalogueItemId == Item.Id)
            .OrderByDescending(m => m.CreatedAt).Take(25).ToListAsync();
        return Page();
    }

    // Recount or move stock: one stock movement each, and a recount that leaves a coming event short is refused
    public async Task<IActionResult> OnPostStockAsync(int? stockOnHand, string? storedAt, string? newLocation, string? note)
    {
        if (!CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
        if (!await LoadAsync()) return NotFound();
        var back = (Side == 1 ? QueryHelpers.AddQueryString(Here, "side", "1") : Here) + "#stock";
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
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect(Side == 1 ? QueryHelpers.AddQueryString(Here, "side", "1") : Here); }
    }

    public async Task<IActionResult> OnPostAddToListAsync(int quantity)
    {
        if (!await LoadAsync()) return NotFound();
        if (ListBeingMade is null) return StatusCode(StatusCodes.Status403Forbidden);
        try { return ReturnWithConfirmation(await CatalogueShared.AddToListAsync(Db, Me, ListBeingMade.Id, Item.Id, quantity)); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect(Side == 1 ? QueryHelpers.AddQueryString(Here, "side", "1") : Here); }
    }
}
