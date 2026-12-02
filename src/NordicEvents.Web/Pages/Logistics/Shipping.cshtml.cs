using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Logistics;

public class ShippingModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public ShipmentStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public string? EventId { get; set; }
    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    public List<Supplier> Carriers { get; private set; } = [];
    public List<Shipment> Rows { get; private set; } = [];
    public Dictionary<ShipmentStatus, int> Counts { get; private set; } = [];
    public List<Event> Events { get; private set; } = [];
    public bool CanSend => Access.CanEdit(Me.Role);

    public async Task OnGetAsync()
    {
        if (View == "carriers")
        {
            Carriers = (await Db.Suppliers.AsNoTracking().OrderBy(s => s.Name).ToListAsync())
                .Where(Pages.Suppliers.SupplierDirectory.IsCarrier)
                .Where(s => string.IsNullOrWhiteSpace(Q) || $"{s.Name} {s.Services} {s.Country}".Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            return;
        }
        var rights = await Access.MapAsync(Db, Me);
        var visible = (await Db.Shipments.AsNoTracking().Include(s => s.Event).Include(s => s.Parcels).ThenInclude(p => p.Asset)
            .OrderByDescending(s => s.CreatedAt).ToListAsync()).Where(s => MaterialsService.CanSeeEvent(s.EventId, rights)
            && s.Parcels.All(p => MaterialsService.CanSeeEvent(p.Asset?.EventId, rights))).ToList();
        Events = visible.Select(s => s.Event).OfType<Event>().DistinctBy(e => e.Id).OrderBy(e => e.Name).ToList();
        var matching = visible.Where(s => (EventId is null || s.EventId == EventId) &&
            (string.IsNullOrWhiteSpace(Q) || string.Join(' ', s.Number, s.FromName, s.ToName, s.Carrier, s.TrackingNumber, s.Event?.Name,
                string.Join(' ', s.Parcels.Select(p => p.Asset?.AssetTag))).Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
        Counts = matching.GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());
        Rows = matching.Where(s => !Status.HasValue || s.Status == Status).ToList();
    }
}
