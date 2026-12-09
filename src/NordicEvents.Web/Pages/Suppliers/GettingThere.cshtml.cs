using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Guides;

namespace NordicEvents.Web.Pages.Suppliers;

// How to get to a venue: airport, train, walk, luggage, where the stands are. Written once here, it fills in the
// delegate guide and staff handbook of every event held at the venue. Admins and event managers change it, and so
// does anyone running an event at this venue (?event= the event they came from).
public class GettingThereModel(AppDb db, GuideService guides) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true, Name = "event")] public string? EventId { get; set; }
    public Venue V { get; private set; } = null!;
    public Event? FromEvent { get; private set; }
    public Dictionary<string, string[]> Values { get; private set; } = [];
    public Dictionary<string, string> Errors { get; private set; } = [];

    public static readonly Field[] Fields =
    [
        Field.H("From the airport", "The way in from the airport most people fly to."),
        new() { Name = "airport", Label = "Airport", Placeholder = "e.g. Copenhagen Airport" },
        new() { Name = "terminal", Label = "Terminal", Placeholder = "e.g. Terminal 3" },
        new() { Name = "station", Label = "Station nearest the venue", Placeholder = "e.g. Copenhagen Central Station" },
        new() { Name = "trainMinutes", Label = "Train from the airport (minutes)", Type = FieldType.Int, Min = 1 },
        new() { Name = "trainEvery", Label = "How often it runs", Placeholder = "e.g. every 10 minutes" },
        new() { Name = "fare", Label = "Fare", Placeholder = "e.g. about DKK 36" },
        new() { Name = "transportApp", Label = "Local transport app", Placeholder = "e.g. the DOT Tickets app" },
        new() { Name = "walkMinutes", Label = "Walk from the station to the venue (minutes)", Type = FieldType.Int, Min = 1 },
        Field.H("At the venue", "Short sentences, as delegates will read them."),
        new() { Name = "exhibition", Label = "Where the stands are", Placeholder = "e.g. Ground floor foyer, next to the main hall" },
        new() { Name = "luggage", Label = "Luggage on the last day", Wide = true, Placeholder = "e.g. Leave it in the free cloakroom by the main entrance." },
        new() { Name = "paying", Label = "Paying", Wide = true, Placeholder = "e.g. Cards are taken almost everywhere; you won't need cash." },
    ];

    public string BackUrl => FromEvent is null ? $"/venues/{V.Id}" : $"/events/{FromEvent.Id}/guides";

    private async Task<IActionResult?> LoadAsync()
    {
        var v = await Db.Venues.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
        if (v is null) return NotFound();
        V = v;
        if (EventId is { Length: > 0 })
            FromEvent = await Db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == EventId && e.VenueId == v.Id);
        var ok = SupplierDirectory.CanEditVenues(Me);
        if (!ok && FromEvent is not null && Access.CanEdit(Me.Role))
            ok = (await Access.ForEventAsync(Db, Me, FromEvent.Id)).Full;
        return ok ? null : StatusCode(StatusCodes.Status403Forbidden);
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        Values = SimpleForm.Values(Fields, await guides.TravelAsync(V.Id) ?? new VenueTravel());
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        var (data, errors) = SimpleForm.Parse(Fields, Request.Form);
        foreach (var n in new[] { "trainMinutes", "walkMinutes" })
            if (data.GetValueOrDefault(n) is int m && m > 600) errors[n] = "That's more than 10 hours: put the minutes";
        if (errors.Count > 0)
        {
            Errors = errors;
            Values = SimpleForm.Posted(Fields, Request.Form);
            return Page();
        }
        var travel = new VenueTravel();
        RecordService.Apply(travel, data);
        await guides.SaveTravelAsync(V, travel, Me, FromEvent?.Id);
        Flash($"Saved. The guides of every event at {V.Name} use it straight away.");
        return Redirect(BackUrl);
    }
}
