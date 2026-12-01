using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Logistics;

public class SendBoxesModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? EventId { get; set; }
    [BindProperty(SupportsGet = true)] public string? BoxId { get; set; }
    [BindProperty] public string? DestinationName { get; set; }
    [BindProperty] public string? City { get; set; }
    [BindProperty] public string? Country { get; set; }
    [BindProperty] public double? Lat { get; set; }
    [BindProperty] public double? Lng { get; set; }
    [BindProperty] public List<string> AssetIds { get; set; } = [];
    [BindProperty] public Dictionary<string, string?> Contents { get; set; } = [];
    public List<Asset> Boxes { get; private set; } = [];
    public List<Event> Events { get; private set; } = [];
    public List<string> KnownPlaces { get; private set; } = [];

    private async Task LoadAsync()
    {
        var rights = await Access.MapAsync(Db, Me);
        var busy = Db.AssetMovements.Where(p => p.Shipment != null &&
            (p.Shipment.Status == ShipmentStatus.Draft || p.Shipment.Status == ShipmentStatus.Ready)).Select(p => p.AssetId);
        var assets = await Db.Assets.AsNoTracking().Include(a => a.CatalogueItem).OrderBy(a => a.AssetTag).ToListAsync();
        KnownPlaces = assets.Where(a => MaterialsService.CanSeeEvent(a.EventId, rights)).Select(a => a.LocationName).Distinct().Order().ToList();
        var unavailable = (await busy.ToListAsync()).ToHashSet();
        Boxes = assets.Where(a => BoxShipping.Sendable.Contains(a.Status) && MaterialsService.CanChangeEvent(a.EventId, Me, rights) && !unavailable.Contains(a.Id)).ToList();
        Events = (await Db.Events.AsNoTracking().Include(e => e.Venue).Where(e => BoxShipping.ActiveEvents.Contains(e.Status))
            .OrderBy(e => e.StartDate).ToListAsync()).Where(e => MaterialsService.CanChangeEvent(e.Id, Me, rights)).ToList();
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!Access.CanEdit(Me.Role)) return StatusCode(403);
        await LoadAsync();
        if (BoxId is not null && Boxes.Any(b => b.Id == BoxId)) AssetIds.Add(BoxId);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!Access.CanEdit(Me.Role)) return StatusCode(403);
        if (ModelState.IsValid)
        {
            try
            {
                var s = await new BoxShipping(Db, Me).DraftAsync(AssetIds, Contents, EventId, DestinationName, City, Country, Lat, Lng);
                Flash("Shipment started. Complete the waybill before booking collection.");
                return Redirect($"/shipping/{s.Id}");
            }
            catch (UserError error) { ModelState.AddModelError("", error.Message); }
        }
        await LoadAsync();
        return Page();
    }
}
