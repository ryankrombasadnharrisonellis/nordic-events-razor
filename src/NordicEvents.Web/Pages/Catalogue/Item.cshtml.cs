using Microsoft.AspNetCore.Mvc;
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

    public CatalogueItem Item { get; private set; } = null!;
    public sealed record OnEvent(EventKitItem Row, Event Event);
    public List<OnEvent> Events { get; private set; } = [];
    public List<CatalogueItem> Versions { get; private set; } = [];
    public List<DesignJob> Jobs { get; private set; } = [];
    public List<StockMovement> History { get; private set; } = [];
    public Event? PlanEvent { get; private set; }
    public CatalogueList? ListBeingMade { get; private set; }
    public bool CanEdit => CatalogueShared.MayEdit(Me);
    public string Back => PlanEvent is not null ? $"/catalogue?plan={PlanEvent.Id}" : ListBeingMade is not null ? $"/catalogue?list={ListBeingMade.Id}" : "/catalogue";
    public string Here => $"/catalogue/{Id}{(PlanEvent is not null ? $"?plan={PlanEvent.Id}" : ListBeingMade is not null ? $"?list={ListBeingMade.Id}" : "")}";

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
        History = await Db.StockMovements.AsNoTracking().Include(m => m.Event).Include(m => m.User).Where(m => m.CatalogueItemId == Item.Id)
            .OrderByDescending(m => m.CreatedAt).Take(25).ToListAsync();
        return Page();
    }

    // Recount or move stock: one stock movement each, and a recount that leaves a coming event short is refused
    public async Task<IActionResult> OnPostStockAsync(int? stockOnHand, string? storedAt, string? note)
    {
        if (!CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
        try { Flash(await CatalogueService.ChangeStockAsync(Db, Me, Id, stockOnHand, storedAt, note)); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; }
        catch (KeyNotFoundException) { return NotFound(); }
        if (!await LoadAsync()) return NotFound();
        return Redirect(Here);
    }

    public async Task<IActionResult> OnPostAddAsync(int quantity)
    {
        if (!await LoadAsync()) return NotFound();
        if (PlanEvent is null) return StatusCode(StatusCodes.Status403Forbidden);
        try { Flash(await materials.AddFromCatalogueAsync(PlanEvent.Id, Item.Id, quantity, null, false, false, Me) + "."); return Redirect(Back + "#item-" + Item.Id); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect(Here); }
    }

    public async Task<IActionResult> OnPostAddToListAsync(int quantity)
    {
        if (!await LoadAsync()) return NotFound();
        if (ListBeingMade is null) return StatusCode(StatusCodes.Status403Forbidden);
        try { Flash(await CatalogueShared.AddToListAsync(Db, ListBeingMade.Id, Item.Id, quantity) + "."); return Redirect(Back + "#item-" + Item.Id); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; return Redirect(Here); }
    }
}
