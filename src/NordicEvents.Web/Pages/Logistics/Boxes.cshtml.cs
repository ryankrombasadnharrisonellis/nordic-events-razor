using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Logistics;

public class BoxesModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public AssetStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public string? EventId { get; set; }
    [BindProperty(SupportsGet = true)] public string? BoxId { get; set; }

    [BindProperty(SupportsGet = true)] public string? Map { get; set; }

    public sealed record MapBox(string Name, string? City, string? Country, string Status, string StatusLabel,
        double? Lat, double? Lng, BoxShipping.Destination? Destination, bool Attention);
    public Dictionary<string, AssetMovement> Routes { get; private set; } = [];
    public List<MapBox> MapRows { get; private set; } = [];

    public List<Asset> Rows { get; private set; } = [];
    public Asset? Box { get; private set; }
    public List<AssetMovement> History { get; private set; } = [];
    public List<Event> Events { get; private set; } = [];
    public bool CanSend => Access.CanEdit(Me.Role);
    public bool CanSendBox { get; private set; }
    public Func<string, EventRights> Rights { get; private set; } = _ => Access.From(Role.Viewer, null);
    [BindProperty(SupportsGet = true)] public bool Moving { get; set; }
    public int MovingCount { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Rights = await Access.MapAsync(Db, Me);
        var all = (await Db.Assets.AsNoTracking().Include(a => a.CatalogueItem).Include(a => a.Event)
            .OrderBy(a => a.AssetTag).ToListAsync()).Where(a => MaterialsService.CanSeeEvent(a.EventId, Rights)).ToList();
        Events = all.Select(a => a.Event).OfType<Event>().DistinctBy(e => e.Id).OrderBy(e => e.Name).ToList();
        MovingCount = all.Count(a => BoxShipping.Moving(a.Status));
        Rows = all.Where(a => (!Moving || BoxShipping.Moving(a.Status)) && (!Status.HasValue || a.Status == Status) && (EventId is null || a.EventId == EventId) &&
            (string.IsNullOrWhiteSpace(Q) || $"{a.AssetTag} {a.LocationName} {a.City} {a.Country} {a.CatalogueItem?.Name} {a.Contents}".Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
        await LoadMapAsync();
        if (BoxId is null) return Page();
        Box = all.FirstOrDefault(b => b.Id == BoxId);
        if (Box is null) return NotFound();
        History = (await Db.AssetMovements.AsNoTracking().Include(p => p.Shipment).Where(p => p.AssetId == Box.Id)
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).ToListAsync())
            .Where(p => MaterialsService.CanSeeEvent(p.EventId, Rights) && MaterialsService.CanSeeEvent(p.Shipment?.EventId, Rights)).ToList();
        CanSendBox = MaterialsService.CanChangeEvent(Box.EventId, Me, Rights) && BoxShipping.Sendable.Contains(Box.Status) &&
            !History.Any(p => p.Shipment is { } s && BoxShipping.Open(s.Status));
        return Page();
    }

    private async Task LoadMapAsync()
    {
        var ids = Rows.Select(a => a.Id).ToArray();
        var trips = (await Db.AssetMovements.AsNoTracking()
            .Where(m => ids.Contains(m.AssetId))
            .GroupBy(m => m.AssetId).Select(g => g.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).First()).ToListAsync())
            .ToDictionary(m => m.AssetId);
        var movingIds = Rows.Where(a => BoxShipping.Moving(a.Status)).Select(a => a.Id).ToArray();
        var activeTrips = (await Db.AssetMovements.AsNoTracking()
            .Where(m => movingIds.Contains(m.AssetId) && m.Status != MovementStatus.Planned && m.Status != MovementStatus.Booked)
            .GroupBy(m => m.AssetId).Select(g => g.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).First()).ToListAsync())
            .ToDictionary(m => m.AssetId);
        bool Visible(AssetMovement movement) =>
            MaterialsService.CanSeeEvent(movement.EventId, Rights) &&
            MaterialsService.CanSeeEvent(BoxShipping.Place(movement)?.EventId, Rights);
        foreach (var box in Rows)
        {
            var move = activeTrips.GetValueOrDefault(box.Id);
            var route = move ?? trips.GetValueOrDefault(box.Id);
            if (route is not null && Visible(route)) Routes[box.Id] = route;
            var visible = move is not null && Visible(move);
            var destination = visible ? BoxShipping.Place(move) ?? new(move!.ToLocation, null, null, null, null, move.EventId) : null;
            if (destination is not null && !MaterialsService.CanSeeEvent(destination.EventId, Rights)) destination = null;
            var attention = visible && (move!.Status is MovementStatus.CustomsHold or MovementStatus.Delayed or MovementStatus.Lost || move.EtaDate < TodayUtc)
                || box.Condition?.Contains("damaged", StringComparison.OrdinalIgnoreCase) == true;
            MapRows.Add(new(box.LocationName, box.City, box.Country, Fmt.Code(box.Status), Fmt.Label(box.Status),
                box.Lat, box.Lng, destination, attention));
        }
    }

    public async Task<IActionResult> OnPostArriveAsync(List<string> assetIds, bool damaged, string? note)
    {
        try
        {
            var count = await new BoxShipping(Db, Me).ArriveAsync(assetIds, null, damaged, note);
            Flash(count == 0 ? "Already marked as arrived." : $"Confirmed arrival for {count} {(count == 1 ? "box" : "boxes")}.");
        }
        catch (UserError error) { TempData["Problem"] = error.Message; }
        return RedirectToPage(new { Q, Status, EventId, BoxId, Map, Moving });
    }
}
