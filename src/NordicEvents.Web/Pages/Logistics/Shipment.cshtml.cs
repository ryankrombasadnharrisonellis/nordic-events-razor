using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Logistics;

public class ShipmentModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty] public BoxShipping.Waybill Form { get; set; } = new();
    [BindProperty] public Dictionary<string, BoxShipping.ParcelFields> Parcels { get; set; } = [];
    public Shipment Shipment { get; private set; } = null!;
    public bool CanEdit { get; private set; }
    public bool CanSeeCosts { get; private set; }

    private async Task<IActionResult?> LoadAsync()
    {
        var s = await Db.Shipments.AsNoTracking().Include(s => s.Event).Include(s => s.Parcels).ThenInclude(p => p.Asset)
            .FirstOrDefaultAsync(s => s.Id == Id || s.Number == Id);
        if (s is null) return NotFound();
        var rights = await Access.MapAsync(Db, Me);
        if (!MaterialsService.CanSeeEvent(s.EventId, rights) || s.Parcels.Any(p => !MaterialsService.CanSeeEvent(p.Asset?.EventId, rights))) return StatusCode(403);
        Shipment = s;
        Id = s.Id;
        CanEdit = MaterialsService.CanChangeEvent(s.EventId, Me, rights) && s.Parcels.All(p => MaterialsService.CanChangeEvent(p.Asset?.EventId, Me, rights));
        CanSeeCosts = s.EventId is null || rights(s.EventId).Money;
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var error = await LoadAsync();
        if (error is not null) return error;
        var s = Shipment;
        Form = new()
        {
            FromCompany = s.FromCompany, FromAddress = s.FromAddress, FromPostcode = s.FromPostcode, FromCity = s.FromCity,
            FromCountry = s.FromCountry, FromContact = s.FromContact, FromPhone = s.FromPhone, FromEmail = s.FromEmail,
            ToCompany = s.ToCompany, ToAddress = s.ToAddress, ToPostcode = s.ToPostcode, ToCity = s.ToCity,
            ToCountry = s.ToCountry, ToContact = s.ToContact, ToPhone = s.ToPhone, ToEmail = s.ToEmail,
            Carrier = s.Carrier, Service = s.Service, TrackingNumber = s.TrackingNumber, Reference = s.Reference, Instructions = s.Instructions,
            CollectionDate = s.CollectionDate is { } from ? DateOnly.FromDateTime(from) : null,
            DeliverBy = s.DeliverBy is { } until ? DateOnly.FromDateTime(until) : null,
            Customs = s.Customs, CustomsReason = s.CustomsReason, CustomsDescription = s.CustomsDescription,
            Cost = CanSeeCosts ? s.Cost : null, CustomsValue = CanSeeCosts ? s.CustomsValue : null
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string action, string? parcelId)
    {
        var error = await LoadAsync();
        if (error is not null) return error;
        if (!CanEdit) return StatusCode(403);
        if (!ModelState.IsValid) return Page();
        try
        {
            Flash(await new BoxShipping(Db, Me).UpdateAsync(Id, action, Form, Parcels, parcelId));
            return action == "cancel" ? Redirect("/shipping") : Redirect($"/shipping/{Id}");
        }
        catch (UserError problem)
        {
            ModelState.AddModelError("", problem.Message);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostArriveAsync(List<string> assetIds, bool damaged, string? note)
    {
        var error = await LoadAsync();
        if (error is not null) return error;
        if (Shipment.Status == ShipmentStatus.Delivered) { Flash("Already marked as arrived."); return Redirect($"/shipping/{Id}"); }
        if (Shipment.Status != ShipmentStatus.InTransit || assetIds.Any(id => Shipment.Parcels.All(p => p.AssetId != id))) return BadRequest();
        try
        {
            var count = await new BoxShipping(Db, Me).ArriveAsync(assetIds, Id, damaged, note);
            Flash(count == 0 ? "Already marked as arrived." : $"Confirmed arrival for {count} {(count == 1 ? "box" : "boxes")}.");
        }
        catch (UserError problem) { TempData["Problem"] = problem.Message; }
        return Redirect($"/shipping/{Id}");
    }
}
