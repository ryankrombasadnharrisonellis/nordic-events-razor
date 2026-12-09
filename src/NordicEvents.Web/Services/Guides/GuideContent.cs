using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NordicEvents.Web.Services.Guides;

// The two guides an event can publish. The delegate guide is for delegates; the staff handbook is for the team.
public static class GuideKinds
{
    public const string Delegate = "DELEGATE";
    public const string Staff = "STAFF";
    public static readonly string[] All = [Delegate, Staff];

    // URL spelling (/events/{id}/guides/delegate) ↔ stored kind
    public static string? FromSlug(string? slug) => slug?.ToLowerInvariant() switch { "delegate" => Delegate, "staff" => Staff, _ => null };
    public static string Slug(string kind) => kind == Staff ? "staff" : "delegate";
    public static string Name(string kind) => kind == Staff ? "Staff handbook" : "Delegate guide";
    public static string Tag(string kind) => kind == Staff ? "Staff only" : "Delegate guide";

    // A secret link: 144 random bits, safe in a URL
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_');
}

// The hand-written parts of a guide (stored as JSON). Everything else comes live from the event.
// Text may use the words of GuideFacts ({event}, {venue}, {terminal}, {checkout}…); text in [square brackets] shows as a "To confirm" chip.
public sealed class GuideContent
{
    public string? Theme { get; set; }
    public string? Welcome { get; set; }
    public string? WelcomeContact { get; set; }
    public string? CountdownLabel { get; set; }
    public List<GuideFact> Glance { get; set; } = [];
    public List<GuideTime> KeyTimes { get; set; } = [];

    // Staff handbook: the day(s) before the doors open
    public string? SetupIntro { get; set; }
    public List<GuideNote> SetupNotes { get; set; } = [];

    // Per programme day (by local date): heading, highlight and notes under the timetable
    public List<GuideDay> Days { get; set; } = [];

    // Staff handbook: who does what
    public string? RolesIntro { get; set; }
    public List<GuideDuty> Duties { get; set; } = [];
    public List<GuideNote> Expect { get; set; } = [];

    public string? TravelIntro { get; set; }
    public List<GuideStep> Journey { get; set; } = [];
    public List<string> FromAirport { get; set; } = [];
    public List<string> GoingHome { get; set; } = [];
    public List<GuideHotel> Hotels { get; set; } = []; // delegate guide: written here; staff handbook: added after the event's hotels
    public string? HotelNote { get; set; }

    public string? PracticalIntro { get; set; }
    public List<GuideNote> Practical { get; set; } = [];

    public List<GuideContact> Contacts { get; set; } = [];
    public string? EmergencyNumber { get; set; }
    public string? EmergencyNote { get; set; }

    public string? ResourcesIntro { get; set; }
    public List<string> DocumentIds { get; set; } = [];

    public string? Footer { get; set; }

    // A colour per section of the guide, by tab id (overview, programme, travel…), as #hex; none = the guide's blue
    public Dictionary<string, string> Colours { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static GuideContent Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return GuideTemplates.Upgrade(JsonSerializer.Deserialize<GuideContent>(json, Options) ?? new()); }
        catch (JsonException) { return new(); }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    // Every piece of text the team wrote (to count "To confirm" chips and find the words used)
    public IEnumerable<string> Texts()
    {
        IEnumerable<string?> Notes(IEnumerable<GuideNote> ns) => ns.SelectMany(n => new[] { n.H, n.B });
        IEnumerable<string?> all =
        [
            Theme, Welcome, WelcomeContact, CountdownLabel, SetupIntro, RolesIntro, TravelIntro, HotelNote, PracticalIntro, EmergencyNumber, EmergencyNote, ResourcesIntro, Footer,
            .. Glance.SelectMany(g => new[] { g.K, g.V, g.S }), .. KeyTimes.SelectMany(k => new[] { k.D, k.T, k.S }),
            .. Notes(SetupNotes), .. Days.SelectMany(d => new[] { d.Eyebrow, d.Headline, d.HeadlineTime }.Concat(Notes(d.Notes))),
            .. Duties.SelectMany(d => new[] { d.What, d.Where, d.Who }), .. Notes(Expect),
            .. Journey.SelectMany(j => new[] { j.Label, j.Detail }), .. FromAirport, .. GoingHome,
            .. Hotels.SelectMany(h => new[] { h.Who, h.Name, h.Address, h.Note }), .. Notes(Practical),
            .. Contacts.SelectMany(c => new[] { c.Name, c.Role }.Concat(c.Lines)),
        ];
        return all.OfType<string>();
    }

    // After a form save: drop empty rows, trim text, keep lists to a sensible size
    public GuideContent Clean()
    {
        static string? T(string? s, int max = 4000) => string.IsNullOrWhiteSpace(s) ? null : (s.Trim().Length > max ? s.Trim()[..max] : s.Trim());
        static List<X> L<X>(IEnumerable<X>? rows, Func<X, bool> keep, int max = 60) => (rows ?? []).Where(r => r is not null && keep(r)).Take(max).ToList();
        static GuideNote N(GuideNote n) => new() { H = T(n.H, 200), B = T(n.B), Hot = n.Hot };
        static bool HasNote(GuideNote n) => n.H is not null || n.B is not null;

        return new()
        {
            Theme = T(Theme, 300), Welcome = T(Welcome), WelcomeContact = T(WelcomeContact), CountdownLabel = T(CountdownLabel, 300),
            Glance = L(Glance.Select(g => new GuideFact { K = T(g.K, 80), V = T(g.V, 200), S = T(g.S, 1000) }), g => g.K is not null || g.V is not null),
            KeyTimes = L(KeyTimes.Select(k => new GuideTime { D = T(k.D, 60), T = T(k.T, 20), S = T(k.S, 300), Hot = k.Hot }), k => k.T is not null || k.S is not null),
            SetupIntro = T(SetupIntro), SetupNotes = L(SetupNotes.Select(N), HasNote),
            Days = L(Days.Select(d => new GuideDay { Date = d.Date, Eyebrow = T(d.Eyebrow, 120), Headline = T(d.Headline, 120), HeadlineTime = T(d.HeadlineTime, 20), Hot = d.Hot,
                Notes = L(d.Notes.Select(N), HasNote, 10) }), d => d.Date is { Length: 10 } && ((d.Eyebrow ?? d.Headline ?? d.HeadlineTime) is not null || d.Hot || d.Notes.Count > 0), 30),
            RolesIntro = T(RolesIntro),
            Duties = L(Duties.Select(d => new GuideDuty { What = T(d.What, 200), Where = T(d.Where, 120), Who = T(d.Who, 300) }), d => d.What is not null, 80),
            Expect = L(Expect.Select(N), HasNote),
            TravelIntro = T(TravelIntro),
            Journey = L(Journey.Select(j => new GuideStep { Label = T(j.Label, 80), Detail = T(j.Detail, 120), Leg = j.Leg }), j => j.Label is not null, 12),
            FromAirport = L(FromAirport.Select(x => T(x, 600)).OfType<string>(), _ => true, 15),
            GoingHome = L(GoingHome.Select(x => T(x, 600)).OfType<string>(), _ => true, 15),
            Hotels = L(Hotels.Select(h => new GuideHotel { Who = T(h.Who, 80), Name = T(h.Name, 160), Address = T(h.Address, 300), Note = T(h.Note, 1000) }), h => h.Name is not null, 10),
            HotelNote = T(HotelNote),
            PracticalIntro = T(PracticalIntro), Practical = L(Practical.Select(N), HasNote),
            Contacts = L(Contacts.Select(c => new GuideContact { Name = T(c.Name, 120), Role = T(c.Role, 200),
                Lines = L((c.Lines ?? []).SelectMany(l => (l ?? "").Split('\n')).Select(l => T(l, 160)).OfType<string>(), _ => true, 6) }), c => c.Name is not null, 20),
            EmergencyNumber = T(EmergencyNumber, 20), EmergencyNote = T(EmergencyNote, 300),
            ResourcesIntro = T(ResourcesIntro), DocumentIds = (DocumentIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(60).ToList(),
            Footer = T(Footer, 300),
            Colours = GuideColours.Clean(Colours),
        };
    }
}

public sealed class GuideFact { public string? K { get; set; } public string? V { get; set; } public string? S { get; set; } }
public sealed class GuideTime { public string? D { get; set; } public string? T { get; set; } public string? S { get; set; } public bool Hot { get; set; } }
public sealed class GuideNote { public string? H { get; set; } public string? B { get; set; } public bool Hot { get; set; } }
public sealed class GuideDuty { public string? What { get; set; } public string? Where { get; set; } public string? Who { get; set; } }
public sealed class GuideStep { public string? Label { get; set; } public string? Detail { get; set; } public bool Leg { get; set; } }
public sealed class GuideHotel { public string? Who { get; set; } public string? Name { get; set; } public string? Address { get; set; } public string? Note { get; set; } }
public sealed class GuideContact { public string? Name { get; set; } public string? Role { get; set; } public List<string> Lines { get; set; } = []; }
public sealed class GuideDay
{
    public string? Date { get; set; } // yyyy-MM-dd, the event's local day
    public string? Eyebrow { get; set; }
    public string? Headline { get; set; }
    public string? HeadlineTime { get; set; }
    public bool Hot { get; set; }
    public List<GuideNote> Notes { get; set; } = [];
}
