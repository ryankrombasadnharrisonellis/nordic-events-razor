using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Events;

// Event settings (the Node app's "Settings" drawer): venue and packages, hotels & dinner, VAT & exchange rates,
// tickets from VMS, delivery of materials and stock for sale. Everything the plan works out its numbers from.
// Admins, event managers, the owner and anyone allowed to change the event's details change everything here;
// Finance changes only the VAT & exchange-rate settings (Node: FINANCE_FIELDS in routes/events.js).
public class SettingsModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Back { get; set; }
    [BindProperty(SupportsGet = true)] public string? Section { get; set; } // "venue" = only the venue booking (Venue tab)

    public Event Event { get; private set; } = null!;
    public bool FinanceOnly { get; private set; }
    public bool VenueOnly { get; private set; }
    public List<Field> Fields { get; private set; } = [];
    public HashSet<string> EditableNames { get; private set; } = [];
    public Dictionary<string, string[]> Values { get; private set; } = [];
    public Dictionary<string, string> Errors { get; private set; } = [];

    // What finance may change (and the headings that keep them readable)
    // The venue booking (Venue tab → Edit booking): also open to whoever edits the Venue area
    private static readonly string[] VenueFields = ["venueRooms", "venueBookingRef", "venueBookedBy", "roomCapacity", "standCapacity", "delegatePackagesContracted",
        "delegatePackagesOption", "delegatePackageRate", "staffPackageRate", "staffPackagesBooked", "venueQuoteMeetings", "venueQuoteRooms"];
    private static readonly string[] FinanceFields = ["vatRate", "ticketVatRate", "vatReclaimOn", "fxRatesAsOf", "fxRatesSource", "venueQuoteMeetings", "venueQuoteRooms"];
    // How each setting is named in the activity feed ("Updated delivery, VAT rate")
    private static readonly Dictionary<string, string> LogLabels = new()
    {
        ["venueRooms"] = "rooms at the venue", ["venueBookingRef"] = "venue booking", ["venueBookedBy"] = "venue booking", ["hotelCheckInTime"] = "hotel times",
        ["hotelCheckOutTime"] = "hotel times", ["dinnerVenue"] = "dinner", ["vatReclaimOn"] = "VAT reclaim", ["vmsProductId"] = "VMS product",
        ["deliveryAddress"] = "delivery", ["deliveryContact"] = "delivery", ["deliveryInstructions"] = "delivery", ["courier"] = "delivery", ["packedBy"] = "delivery",
        ["stockPreviousEvent"] = "stock settings", ["fxRates"] = "exchange rates", ["fxRatesAsOf"] = "exchange rates", ["fxRatesSource"] = "exchange rates",
        ["dinnerDate"] = "dinner date", ["stockCountDate"] = "stock count date", ["roomCapacity"] = "room capacity",
        ["delegatePackagesContracted"] = "contracted delegate packages", ["delegatePackagesOption"] = "option ceiling", ["staffPackagesBooked"] = "team packages booked",
        ["standCapacity"] = "stands available", ["dinnerFoodTotal"] = "dinner food", ["dinnerDrinksTotal"] = "dinner drinks", ["delegatePackageRate"] = "delegate package rate",
        ["staffPackageRate"] = "team package rate", ["venueQuoteMeetings"] = "venue total for meetings", ["venueQuoteRooms"] = "venue total for rooms",
        ["vatRate"] = "VAT rate", ["ticketVatRate"] = "ticket VAT rate", ["stockDiscount"] = "event discount", ["stockVatRate"] = "VAT on stock",
    };

    public string ReturnUrl => Back is { Length: > 0 } b && b.StartsWith($"/events/{Event.Id}") ? b : $"/events/{Event.Id}";
    private List<string> OtherCurrencies => EventOptions.Currencies.Where(c => c != Event.Currency).ToList();

    private static Dictionary<string, decimal> Rates(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<Dictionary<string, decimal>>(json, Json.Options) ?? []; }
        catch (JsonException) { return []; }
    }

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.Include(x => x.Brands).ThenInclude(b => b.Brand).FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        var r = await Access.ForEventAsync(Db, Me, e.Id);
        var all = Access.CanEdit(Me.Role) && (r.Full || r.CanEditEvent);
        VenueOnly = Section == "venue" && !e.IsVirtual && (all || (Access.CanEdit(Me.Role) && r.Edits("venue")));
        FinanceOnly = !all && !VenueOnly && Me.Role == Role.Finance && (!r.Custom || r.Edits("budget"));
        if (!all && !FinanceOnly && !VenueOnly) return StatusCode(StatusCodes.Status403Forbidden);

        var cur = e.Currency;
        var city = Tz.City(e.Timezone);
        List<Field> fields =
        [
            Field.H("Venue", "The venue booking itself. The room and stand limits are checked on the Overview against the people and stands booked."),
            new() { Name = "venueRooms", Label = "Rooms we use", Wide = true, Placeholder = "e.g. Ballroom 1+2+3 (plenary) · exhibition in the foyer" },
            new() { Name = "venueBookingRef", Label = "Venue booking ref" },
            new() { Name = "venueBookedBy", Label = "Booked by (company)", Placeholder = "e.g. Nordic Laboratories ApS" },
            new() { Name = "roomCapacity", Label = "Most people in the room", Type = FieldType.Int },
            new() { Name = "standCapacity", Label = "Exhibitor stands available", Type = FieldType.Int },
            Field.H("Venue packages", "What the venue charges per person per day (day delegate rate). The budget works out the venue cost from this and the people coming."),
            new() { Name = "delegatePackagesContracted", Label = "Delegate packages per day (contracted)", Type = FieldType.Int },
            new() { Name = "delegatePackagesOption", Label = "Option ceiling", Type = FieldType.Int },
            new() { Name = "delegatePackageRate", Label = $"Delegate package, per person per day incl. VAT ({cur})", Type = FieldType.Money, IsMoney = true },
            new() { Name = "staffPackageRate", Label = $"Team package rate incl. VAT ({cur})", Type = FieldType.Money, IsMoney = true, Hint = "Empty = same as the delegate rate" },
            new() { Name = "staffPackagesBooked", Label = "Team packages booked per day", Type = FieldType.Int, Hint = "Paid even if unused" },
            Field.H("Hotels & dinner", "Check-in times for the team's hotels, and the speaker & VIP dinner. Dinner costs go into the budget."),
            new() { Name = "hotelCheckInTime", Label = "Hotel check-in", Placeholder = "15:00" },
            new() { Name = "hotelCheckOutTime", Label = "Hotel check-out", Placeholder = "12:00" },
            new() { Name = "dinnerDate", Label = $"Speaker & VIP dinner ({city} time)", Type = FieldType.DateTime, EventZone = true },
            new() { Name = "dinnerVenue", Label = "Dinner venue" },
            new() { Name = "dinnerFoodTotal", Label = $"Dinner food incl. VAT ({cur})", Type = FieldType.Money, IsMoney = true },
            new() { Name = "dinnerDrinksTotal", Label = $"Dinner drinks incl. VAT ({cur})", Type = FieldType.Money, IsMoney = true },
            Field.H("VAT & exchange rates", $"How the budget handles VAT, and the rates used to turn other currencies into {cur}. Finance usually fills this in."),
            new() { Name = "vatRate", Label = "VAT on costs %", Type = FieldType.Pct, Step = "any" },
            new() { Name = "ticketVatRate", Label = "VAT included in ticket prices %", Type = FieldType.Pct, Step = "any" },
            new() { Name = "vatReclaimOn", Label = "VAT reclaim", Type = FieldType.Bool, CheckLabel = "Count VAT we can reclaim (off = all costs at full price)" },
            .. OtherCurrencies.Select(c => new Field { Name = $"fx_{c}", Label = $"1 {c} = ? {cur}", Type = FieldType.Float, Step = "any", Local = true }),
            new() { Name = "fxRatesAsOf", Label = "Rates date", Type = FieldType.Date, Hint = "Update the rates before reconciling" },
            new() { Name = "fxRatesSource", Label = "Rates source" },
            new() { Name = "venueQuoteMeetings", Label = $"Venue's own total for meetings incl. VAT ({cur})", Type = FieldType.Money, IsMoney = true, Hint = "From the venue's booking - checked against our budget" },
            new() { Name = "venueQuoteRooms", Label = $"Venue's own total for rooms incl. VAT ({cur})", Type = FieldType.Money, IsMoney = true },
            Field.H("Tickets from VMS", "Which VMS product the tickets are sold as. Delegates on the Attendees tab come from its orders."),
            new() { Name = "vmsProductId", Label = "VMS ticket product", Placeholder = "e.g. VMS-P-CONF-CPH-2027", Hint = "Delegates come from this product's orders" },
            Field.H("Delivery of materials", "Where the boxes go and who receives them. Shown on the Event materials tab for whoever packs and sends the boxes."),
            new() { Name = "deliveryAddress", Label = "Delivery address", Wide = true },
            new() { Name = "deliveryContact", Label = "Delivery contact" },
            new() { Name = "courier", Label = "Courier" },
            new() { Name = "packedBy", Label = "Packed by" },
            new() { Name = "deliveryInstructions", Label = "Delivery date & instructions", Type = FieldType.Textarea, Wide = true },
            Field.H("Stock for sale", "Supplements we sell at the event: the event discount and VAT used on the price lists and offer sheets."),
            new() { Name = "stockDiscount", Label = "Event discount %", Type = FieldType.Pct, Step = "any" },
            new() { Name = "stockVatRate", Label = "VAT on stock %", Type = FieldType.Pct, Step = "any", Hint = "Empty = VAT on costs" },
            new() { Name = "stockCountDate", Label = "Stock count date", Type = FieldType.Date },
            new() { Name = "stockPreviousEvent", Label = "Stock coming back from", Placeholder = "e.g. Frankfurt" },
        ];
        if (VenueOnly)
        {
            var at = fields.FindIndex(f => f.Name == "venueQuoteMeetings");
            fields.Insert(at, Field.H("The venue's own totals", "From the venue's booking confirmation. The Budget tab checks them against what we've budgeted."));
            fields = fields.Where(f => VenueFields.Contains(f.Name) || (!f.IsInput && f.Label is "Venue" or "Venue packages" or "The venue's own totals")).ToList();
        }
        if (FinanceOnly) fields = fields.Where(f => FinanceFields.Contains(f.Name) || f.Name.StartsWith("fx_") || f.Label == "VAT & exchange rates").ToList();
        if (!r.Money) fields = fields.Where(f => !f.IsMoney).ToList();
        Fields = fields;
        EditableNames = fields.Where(f => f.IsInput).Select(f => f.Name).ToHashSet();
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        var rates = Rates(Event.FxRates);
        foreach (var f in Fields.Where(f => f.IsInput))
            Values[f.Name] = f.Name.StartsWith("fx_")
                ? rates.TryGetValue(f.Name[3..], out var r) ? [r.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)] : []
                : RecordService.FormValue(f, RecordService.Get(Event, f), Event);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        var data = new Dictionary<string, object?>();
        var rates = new Dictionary<string, decimal>();
        foreach (var f in Fields.Where(f => f.IsInput))
        {
            var raw = Request.Form[f.Name].Select(x => x ?? "").ToArray();
            try
            {
                var v = RecordService.ParseValue(f, raw, Event);
                if (f.Name.StartsWith("fx_"))
                {
                    if (v is decimal d && d <= 0) throw new UserError($"The {f.Name[3..]} rate must be a number above 0");
                    if (v is decimal rate) rates[f.Name[3..]] = rate;
                }
                // VAT on costs and in tickets can't be "not set": empty = 0%
                else data[f.Name] = v is null && f.Name is "vatRate" or "ticketVatRate" ? 0m : v;
            }
            catch (UserError ex) { Errors[f.Name] = ex.Message.Replace("must be a number of 0 or more", "must be a number above 0"); }
        }
        if (Errors.Count > 0)
        {
            foreach (var name in EditableNames) Values[name] = Request.Form[name].Select(x => x ?? "").ToArray();
            return Page();
        }
        if (Fields.Any(f => f.Name.StartsWith("fx_")))
        {
            var before = Rates(Event.FxRates);
            if (!before.OrderBy(k => k.Key).SequenceEqual(rates.OrderBy(k => k.Key))) data["fxRates"] = JsonSerializer.Serialize(rates);
        }

        var was = RecordService.Snapshot(Event);
        RecordService.KeepSameDays(Fields, Event, data);
        RecordService.Apply(Event, data);
        var now = RecordService.Snapshot(Event);
        var changed = data.Keys.Where(k => !Equals(was.GetValueOrDefault(k), now.GetValueOrDefault(k))).Select(k => LogLabels.GetValueOrDefault(k, k)).Distinct().ToList();
        if (changed.Count == 0) { Flash("Nothing to change."); return Redirect(ReturnUrl); }
        Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "Event", EntityId = Event.Id, Summary = $"Updated {string.Join(", ", changed)}" });
        await Db.SaveChangesAsync();
        Flash(FinanceOnly ? "VAT & exchange rates saved." : VenueOnly ? "Venue booking saved." : "Settings saved.");
        return Redirect(ReturnUrl);
    }
}
