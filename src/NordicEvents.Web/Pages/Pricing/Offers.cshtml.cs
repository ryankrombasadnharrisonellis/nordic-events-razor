using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Offers;

namespace NordicEvents.Web.Pages.Pricing;

// Offer sheets for events: made from the two standard designs, edited per event, printed.
public class OffersModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? EventId { get; set; }
    public sealed record Row(OfferSheet Sheet, Event Event, bool CanEdit);
    public List<Row> Rows { get; private set; } = [];
    public List<Event> Events { get; private set; } = [];
    public List<Event> CanCreateFor { get; private set; } = [];
    public const string FromEventKind = "EVENT_OFFERS";
    public static string Design(OfferSheet s) => s.Kind == OfferKinds.Products && OfferSheetContent.Parse(s.Content).FromEvent ? "Event offers" : OfferKinds.Name(s.Kind);

    private async Task LoadAsync()
    {
        var rights = await Access.MapAsync(Db, Me);
        var events = await Db.Events.AsNoTracking().Where(e => e.Status != EventStatus.Cancelled).OrderByDescending(e => e.StartDate).ToListAsync();
        Events = events.Where(e => OfferAccess.Sees(rights(e.Id))).ToList();
        CanCreateFor = Events.Where(e => OfferAccess.Edits(Me, rights(e.Id))).ToList();
        var ids = Events.Select(e => e.Id).ToList();
        var sheets = await Db.OfferSheets.AsNoTracking().Where(s => ids.Contains(s.EventId) && (EventId == null || s.EventId == EventId))
            .OrderByDescending(s => s.UpdatedAt).ToListAsync();
        Rows = sheets.Select(s => new Row(s, Events.First(e => e.Id == s.EventId), OfferAccess.Edits(Me, rights(s.EventId)))).ToList();
    }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostCreateAsync(string eventId, string kind, string? title)
    {
        await LoadAsync();
        var e = CanCreateFor.FirstOrDefault(x => x.Id == eventId);
        if (e is null) return StatusCode(StatusCodes.Status403Forbidden);
        if (kind == FromEventKind) return await OnPostFromEventAsync(eventId);
        if (OfferKinds.All.All(k => k.Kind != kind)) return BadRequest();
        var sheet = new OfferSheet
        {
            EventId = e.Id, Kind = kind, UpdatedById = Me.Id,
            Title = string.IsNullOrWhiteSpace(title) ? $"{OfferKinds.Name(kind)} · {e.Name}" : title.Trim()[..Math.Min(120, title.Trim().Length)],
            Content = OfferTemplates.Create(kind, e).ToJson(),
        };
        Db.OfferSheets.Add(sheet);
        Db.Activities.Add(new() { EventId = e.Id, UserId = Me.Id, Action = "created", Entity = "OfferSheet", EntityId = sheet.Id, Summary = $"Made the offer sheet {sheet.Title}" });
        await Db.SaveChangesAsync();
        Flash(kind == OfferKinds.Products ? "Offer sheet made. Tick the products to put on it, then print." : "Offer sheet made from the standard design. Change the prices and text, then print.");
        return Redirect($"/pricing/offers/{sheet.Id}/edit" + (kind == OfferKinds.Products ? "#products" : ""));
    }

    // "Offer sheet" on an event's Pricing & orders tab: the event's own sheet made from its offers (made the first time)
    public async Task<IActionResult> OnPostFromEventAsync(string eventId)
    {
        await LoadAsync();
        var sheet = Rows.Where(r => r.Event.Id == eventId && r.Sheet.Kind == OfferKinds.Products && OfferSheetContent.Parse(r.Sheet.Content).FromEvent)
            .Select(r => r.Sheet).FirstOrDefault();
        if (sheet is not null) return Redirect($"/pricing/offers/{sheet.Id}/edit");
        var e = CanCreateFor.FirstOrDefault(x => x.Id == eventId);
        if (e is null) return StatusCode(StatusCodes.Status403Forbidden);
        sheet = new OfferSheet
        {
            EventId = e.Id, Kind = OfferKinds.Products, UpdatedById = Me.Id,
            Title = $"Event offers · {e.Name}"[..Math.Min(120, $"Event offers · {e.Name}".Length)],
            Content = OfferTemplates.FromEventOffers(e).ToJson(),
        };
        Db.OfferSheets.Add(sheet);
        Db.Activities.Add(new() { EventId = e.Id, UserId = Me.Id, Action = "created", Entity = "OfferSheet", EntityId = sheet.Id, Summary = $"Made the offer sheet {sheet.Title} from the event's offers" });
        await Db.SaveChangesAsync();
        Flash("Offer sheet made from this event's offers. It follows them: change an offer on Pricing & orders and the sheet changes too.");
        return Redirect($"/pricing/offers/{sheet.Id}/edit");
    }

    public async Task<IActionResult> OnPostDeleteAsync(string id)
    {
        await LoadAsync();
        var row = Rows.FirstOrDefault(r => r.Sheet.Id == id);
        if (row is null) return NotFound();
        if (!row.CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
        if (await Db.OfferSheets.Where(s => s.Id == id).ExecuteDeleteAsync() > 0)
        {
            Db.Activities.Add(new() { EventId = row.Event.Id, UserId = Me.Id, Action = "deleted", Entity = "OfferSheet", EntityId = id, Summary = $"Removed the offer sheet {row.Sheet.Title}" });
            await Db.SaveChangesAsync();
            Flash("Offer sheet removed.");
        }
        return Redirect("/pricing/offers" + (EventId is null ? "" : $"?eventId={Uri.EscapeDataString(EventId)}"));
    }
}
