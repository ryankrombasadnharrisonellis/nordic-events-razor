using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;

namespace NordicEvents.Web.Services.Guides;

// How to get to a venue, written once on the venue and used by the guides of every event held there
// (stored as JSON in event_guides."VenueGuide", see db/2026-12-02-event-guides.sql).
public sealed class VenueTravel
{
    public string? Airport { get; set; }      // Copenhagen Airport
    public string? Terminal { get; set; }     // Terminal 3
    public string? Station { get; set; }      // Copenhagen Central Station (the station nearest the venue)
    public int? TrainMinutes { get; set; }    // airport → station
    public string? TrainEvery { get; set; }   // every 10 minutes
    public string? Fare { get; set; }         // about DKK 36
    public string? TransportApp { get; set; } // the DOT Tickets app
    public int? WalkMinutes { get; set; }     // station → venue
    public string? Luggage { get; set; }      // Free cloakroom by the main entrance.
    public string? Exhibition { get; set; }   // Ground floor foyer, next to the main hall
    public string? Paying { get; set; }       // Cards are taken almost everywhere; you won't need cash.

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static VenueTravel Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<VenueTravel>(json, Options) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public string ToJson() => JsonSerializer.Serialize(Clean(), Options);

    public VenueTravel Clean()
    {
        static string? T(string? s, int max = 300) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();
        static int? M(int? m) => m is > 0 and <= 600 ? m : null;
        return new()
        {
            Airport = T(Airport, 120), Terminal = T(Terminal, 60), Station = T(Station, 120), TrainMinutes = M(TrainMinutes), TrainEvery = T(TrainEvery, 80),
            Fare = T(Fare, 80), TransportApp = T(TransportApp, 120), WalkMinutes = M(WalkMinutes), Luggage = T(Luggage), Exhibition = T(Exhibition, 200), Paying = T(Paying),
        };
    }
}

// The words a guide's text can use ({terminal}, {checkout}…) and what they stand for at this event: from the event,
// its venue's "Getting there" details and the agenda. A word with nothing behind it yet shows as a "To confirm" chip,
// so the guide never needs retyping: fill the detail in once in its own place and every guide picks it up.
public sealed class GuideFacts
{
    public sealed record Word(string Token, string Label, string? Value, string Missing, string Where, string? Link);

    private readonly Dictionary<string, Word> words;
    public IReadOnlyList<Word> Words { get; }
    public (string Number, string Note) Emergency { get; }
    public string Country { get; }

    private static readonly CultureInfo GB = CultureInfo.GetCultureInfo("en-GB");

    private GuideFacts(List<Word> list, (string, string) emergency, string country)
    {
        Words = list;
        words = list.ToDictionary(w => w.Token);
        Emergency = emergency;
        Country = country;
    }

    private static string Minutes(int m) => m == 1 ? "1 minute" : $"{m} minutes";

    // What each word stands for. venue = the venue's Getting there details (null when it has none yet).
    public static GuideFacts For(Event e, VenueTravel? venue)
    {
        var t = venue ?? new VenueTravel();
        var v = e.Venue;
        var tz = e.Timezone;
        var venueLink = v is null ? $"/events/{e.Id}/edit" : $"/venues/{v.Id}/getting-there?event={e.Id}";
        var venueWhere = v is null ? "Add a venue to the event" : $"Getting there, on {v.Name}";
        var station = t.Station ?? "the central station";
        var list = new List<Word>
        {
            new("{event}", "Event name", e.Name, e.Name, "The event", null),
            new("{city}", "City", e.City ?? v?.City, "the city", "The event", null),
            new("{venue}", "Venue", v?.Name, "the venue", "The event", null),
            // Getting there (the venue)
            new("{airport}", "Airport", t.Airport, "Airport", venueWhere, venueLink),
            new("{terminal}", "Terminal", t.Terminal, "[Terminal]", venueWhere, venueLink),
            new("{station}", "Station nearest the venue", t.Station, "Central Station", venueWhere, venueLink),
            new("{trainTime}", "Train from the airport", t.TrainMinutes is { } tm ? Minutes(tm) : null, "[How long]", venueWhere, venueLink),
            new("{trainEvery}", "How often the train runs", t.TrainEvery, "[How often]", venueWhere, venueLink),
            new("{fare}", "Train fare", t.Fare, "[Fare]", venueWhere, venueLink),
            new("{app}", "Local transport app", t.TransportApp, "[Local transport app]", venueWhere, venueLink),
            new("{walk}", "Walk from the station", t.WalkMinutes is { } wm ? Minutes(wm) : null, "[Minutes]", venueWhere, venueLink),
            new("{fromStation}", "How far the venue is from the station", t.WalkMinutes is { } w2 ? $"{Minutes(w2)}' walk from {station}." : null, "[How far it is from the station]", venueWhere, venueLink),
            new("{doorToDoor}", "Door to door", t.TrainMinutes is { } a && t.WalkMinutes is { } b ? $"About {Minutes(a + b)} from the airport to the venue." : null, "[Door-to-door time]", venueWhere, venueLink),
            new("{luggage}", "Luggage at the venue", t.Luggage, "[Luggage storage at the venue]", venueWhere, venueLink),
            new("{exhibition}", "Where the stands are", t.Exhibition, "[Where the stands are]", venueWhere, venueLink),
            new("{paying}", "Paying", t.Paying, "[Cash or card]", venueWhere, venueLink),
            // The event
            new("{checkout}", "Hotel check-out", e.HotelCheckOutTime, "[Check-out time]", "Event settings, Hotels & dinner", $"/events/{e.Id}/settings?back={Uri.EscapeDataString($"/events/{e.Id}/guides")}"),
        };

        // The agenda: the staff briefing on the first day, and the staff dinner
        var first = PlanCalculator.EventDays(e).FirstOrDefault();
        var briefing = e.Sessions.Where(s => s.Title.Contains("briefing", StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => first is not null && Tz.DayKey(s.StartsAt, tz) == first ? 0 : 1).ThenBy(s => s.StartsAt).FirstOrDefault();
        var dinner = e.Sessions.Where(s => Regex.IsMatch(s.Title, @"\b(staff|team)\s+dinner\b", RegexOptions.IgnoreCase)).OrderBy(s => s.StartsAt).FirstOrDefault();
        var agenda = $"/events/{e.Id}?tab=agenda";
        list.Add(new("{briefing}", "Staff briefing", briefing is null ? null : Tz.Time(briefing.StartsAt, tz), "[Briefing time]", "A \"Staff briefing\" session on the agenda", agenda));
        list.Add(new("{staffArrive}", "Staff at the venue by", briefing is null ? null : Tz.Time(briefing.StartsAt.AddMinutes(-15), tz), "[Arrival time]", "15 minutes before the staff briefing", agenda));
        list.Add(new("{staffDinner}", "Staff dinner", dinner is null ? null
            : $"{Tz.Local(dinner.StartsAt, tz).ToString("dddd", GB)} at {Tz.Time(dinner.StartsAt, tz)}{(string.IsNullOrWhiteSpace(dinner.Room) ? "" : $", {dinner.Room.Trim()}")}",
            "[Day, time and place]", "A \"Staff dinner\" session on the agenda (with the restaurant as its room)", agenda));

        var country = (v?.Country is { Length: > 0 } vc ? vc : e.Country) ?? "";
        return new(list, EmergencyFor(country), country);
    }

    // The emergency number of the country the event is in
    public static (string Number, string Note) EmergencyFor(string? country)
    {
        var c = (country ?? "").Trim().ToLowerInvariant();
        if (c is "uk" or "gb" or "united kingdom" or "great britain" or "england" or "scotland" or "wales" or "northern ireland")
            return ("999", "Free from any phone in the UK. 112 works too.");
        if (c is "ireland" or "republic of ireland" or "ie") return ("112", "Free from any phone. 999 works too.");
        if (c is "usa" or "us" or "united states" or "united states of america" or "canada") return ("911", "Free from any phone.");
        if (c is "australia") return ("000", "Free from any phone. 112 works from mobiles.");
        return ("112", "Free from any phone in Europe.");
    }

    // Each {word} replaced by its value, or by its stand-in ([chip] or a plain word) while it isn't filled in
    private static readonly Regex Token = new(@"\{[a-zA-Z]+\}");
    public string? Fill(string? text) => text is null ? null : Token.Replace(text, m => words.TryGetValue(m.Value, out var w) ? w.Value ?? w.Missing : m.Value);

    // The words used in a guide's text (by token), to show what fills itself in and what is still missing
    public List<Word> UsedIn(string text) => Words.Where(w => w.Link is not null && text.Contains(w.Token, StringComparison.Ordinal)).ToList();
}
