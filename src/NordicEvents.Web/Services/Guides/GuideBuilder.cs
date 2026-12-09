using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;

namespace NordicEvents.Web.Services.Guides;

// What a guide page shows: the event's live data (dates, venue, programme, speakers, hotels, team) plus the
// guide's own text. Built fresh on every request, so a change to the agenda shows on the next refresh.
// Nothing here carries money, delegates or private notes.
public sealed record GuideView(
    string Kind, string Title, string? Theme, string Tag, string DatesLine, string VenueLine, string? Accent,
    List<(string Id, string Label)> Tabs,
    string WelcomeEyebrow, string? Welcome, string? WelcomeContact, (string Big, string Text, bool Live)? Countdown,
    List<GuideFact> Glance, List<GuideTime> KeyTimes,
    string? SetupTitle, string? SetupIntro, List<GuideNote> SetupNotes,
    List<GuideBuilder.ProgrammeDay> Days, string TzNote,
    List<GuideBuilder.SpeakerCard> Speakers,
    string? RolesIntro, List<GuideDuty> Duties, List<GuideNote> Expect, List<GuideBuilder.TeamMember> Team,
    string? TravelIntro, List<GuideStep> Journey, List<string> FromAirport, List<string> GoingHome,
    string HotelsTitle, List<GuideBuilder.HotelCard> Hotels, string? HotelNote, List<(string Label, string Url)> MapLinks,
    string? PracticalIntro, List<GuideNote> Practical,
    string? ResourcesIntro, List<GuideBuilder.Resource> Resources,
    List<GuideContact> Contacts, string EmergencyNumber, string? EmergencyNote,
    string? Footer, string? Timezone, IReadOnlyDictionary<string, string>? Colours = null)
{
    // The CSS variables that give one section (tab id) its own colour, or null for the guide's blue
    public string? SectionStyle(string tab) => Colours is not null && Colours.TryGetValue(tab, out var c) ? GuideColours.Style(c) : null;

    // The title in two lines: "Nordic Conference" / "Copenhagen 2027" (the city and what follows, in the accent colour)
    public (string Main, string? Accent) TitleLines(string? city)
    {
        var i = string.IsNullOrWhiteSpace(city) ? -1 : Title.IndexOf(city, StringComparison.OrdinalIgnoreCase);
        return i > 0 ? (Title[..i].Trim(), Title[i..].Trim()) : (Title, null);
    }

    public bool IsStaff => Kind == GuideKinds.Staff;
    private static readonly JsonSerializerOptions VersionJson = new() { IncludeFields = true };

    // Changes whenever anything shown changes: the open page checks it and offers a refresh
    public string Version()
    {
        var json = JsonSerializer.Serialize(this with { Countdown = null }, VersionJson);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
    }
}

public static class GuideBuilder
{
    public sealed record Slot(string Time, string Title, string? Who, string? Room, string Kind, long StartMs, long EndMs);
    public sealed record ProgrammeDay(string Date, string Name, string DateLabel, bool SetupDay, string Eyebrow,
        string? Headline, string? HeadlineTime, bool Hot, List<Slot> Sessions, List<GuideNote> Notes);
    public sealed record SpeakerCard(string Id, string Name, string? Role, string? Bio, string? Photo, List<(string When, string Title)> Sessions);
    // Staff attending: names and days only - nobody is called out with a personal role or duties (Ryan, 2 Dec)
    public sealed record TeamMember(string Name, string? Days, bool Lead);
    public sealed record HotelCard(string? Who, string Name, string? Address, string? Note, List<string> People, string MapUrl, bool FromEvent = false);
    public sealed record Resource(string Name, string Ext, string? Size, string Url, bool Download);

    private static readonly CultureInfo GB = CultureInfo.GetCultureInfo("en-GB");
    private static readonly PersonGroup[] TeamGroups = [PersonGroup.Staff, PersonGroup.SalesRep, PersonGroup.Clinical, PersonGroup.Videographer];

    // Everything a guide reads, in one query
    public static Task<Event?> LoadEventAsync(AppDb db, string eventId) =>
        db.Events.AsNoTracking().AsSplitQuery()
            .Include(e => e.Venue).Include(e => e.Hotels).Include(e => e.Documents)
            .Include(e => e.Sessions).ThenInclude(s => s.Speakers).ThenInclude(sp => sp.Speaker)
            .Include(e => e.Staff)
            .FirstOrDefaultAsync(e => e.Id == eventId);

    // Which sessions a guide shows: delegates see public sessions only, never set-up or pack-down
    public static bool Shows(Session s, string kind) =>
        kind == GuideKinds.Staff || (s.IsPublic && s.Type is not (SessionType.Setup or SessionType.Breakdown));

    private static string SlotKind(SessionType t) => t switch
    {
        SessionType.Break or SessionType.Meal or SessionType.Registration or SessionType.Setup or SessionType.Breakdown => "soft",
        SessionType.Networking => "social",
        _ => "",
    };

    private static DateTime FromKey(string k) => DateTime.ParseExact(k, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    // The set-up day (date-only, saved at midday UTC) when it falls before the first conference day
    private static string? SetupKey(Event e) =>
        e.SetupDate is { } s && string.CompareOrdinal(PlanCalculator.DayKey(s), Tz.DayKey(e.StartDate, e.Timezone)) < 0 ? PlanCalculator.DayKey(s) : null;

    // Programme days with their sessions (without the guide's own notes)
    public static List<ProgrammeDay> ProgrammeDays(Event e, string kind, GuideContent? content = null)
    {
        var tz = e.Timezone;
        var conference = PlanCalculator.EventDays(e);
        var setup = kind == GuideKinds.Staff ? SetupKey(e) : null;
        var shown = e.Sessions.Where(s => Shows(s, kind)).OrderBy(s => s.StartsAt).ThenBy(s => s.Title).ToList();
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var k in conference) keys.Add(k);
        if (setup is not null) keys.Add(setup);
        foreach (var s in shown) keys.Add(Tz.DayKey(s.StartsAt, tz));
        var days = new List<ProgrammeDay>();
        var n = 0;
        foreach (var key in keys.Take(30))
        {
            var isSetup = !conference.Contains(key) && string.CompareOrdinal(key, conference.FirstOrDefault() ?? key) < 0;
            if (!isSetup) n++;
            var slots = shown.Where(s => Tz.DayKey(s.StartsAt, tz) == key).Select(s => new Slot(
                Tz.Time(s.StartsAt, tz), s.Title,
                string.Join(", ", s.Speakers.Select(x => x.Speaker?.Name).OfType<string>()) is { Length: > 0 } who ? who : null,
                s.Room, SlotKind(s.Type),
                new DateTimeOffset(DateTime.SpecifyKind(s.StartsAt, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                new DateTimeOffset(DateTime.SpecifyKind(s.EndsAt > s.StartsAt ? s.EndsAt : s.StartsAt.AddHours(1), DateTimeKind.Utc)).ToUnixTimeMilliseconds())).ToList();
            var extra = content?.Days.FirstOrDefault(d => d.Date == key);
            var date = FromKey(key);
            days.Add(new(key, date.ToString("dddd", GB), date.ToString("d MMMM", GB), isSetup,
                extra?.Eyebrow ?? (isSetup ? "Arrivals · Set-up" : $"Day {n}"),
                extra?.Headline ?? slots.FirstOrDefault()?.Title, extra?.Headline is not null ? extra.HeadlineTime : slots.FirstOrDefault()?.Time,
                extra?.Hot ?? false, slots, extra?.Notes ?? []));
        }
        return days;
    }

    public static string DayRange(string first, string last)
    {
        var a = FromKey(first); var b = FromKey(last);
        if (first == last) return a.ToString("ddd d MMM", GB);
        return a.Month == b.Month ? $"{a.ToString("ddd d", GB)} – {b.ToString("ddd d MMM", GB)}" : $"{a.ToString("ddd d MMM", GB)} – {b.ToString("ddd d MMM", GB)}";
    }

    private static string GoogleMaps(string q) => "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(q);

    // Fill {event}, {city}, {venue} and the other words of GuideFacts (from the venue's Getting there and the agenda)
    public static string? Fill(string? text, Event e) => GuideFacts.For(e, null).Fill(text);
    public static string? Fill(string? text, GuideFacts f) => f.Fill(text);

    private static GuideNote Fill(GuideNote n, GuideFacts f) => new() { H = f.Fill(n.H), B = f.Fill(n.B), Hot = n.Hot };

    public static GuideView Build(Event e, string kind, GuideContent content, IReadOnlyDictionary<string, User> users,
        IReadOnlyDictionary<string, (string FileName, long Bytes)> files, Func<Document, string> fileUrl, DateTime nowUtc, VenueTravel? travel = null)
    {
        var fx = GuideFacts.For(e, travel);
        var staff = kind == GuideKinds.Staff;
        var tz = e.Timezone;
        var days = ProgrammeDays(e, kind, content).Select(d => d with { Eyebrow = Fill(d.Eyebrow, fx)!, Headline = Fill(d.Headline, fx), Notes = d.Notes.Select(n => Fill(n, fx)).ToList() }).ToList();
        var conferenceDays = days.Where(d => !d.SetupDay).ToList();
        var first = (staff ? days : conferenceDays).FirstOrDefault()?.Date ?? Tz.DayKey(e.StartDate, tz);
        var last = days.LastOrDefault()?.Date ?? Tz.DayKey(e.EndDate, tz);
        var venue = e.Venue;
        var venueAddress = venue is null ? null : GuideTemplates.Address(venue);

        // Countdown in the event's own time zone
        var today = Tz.Today(tz);
        (string, string, bool)? countdown = null;
        var until = (FromKey(first) - FromKey(today)).Days;
        if (e.DatesTbc) countdown = null; // no dates yet: nothing to count down to
        else if (until > 1) countdown = ($"{until} days", $"until {Fill(content.CountdownLabel, fx) ?? "the event"}", false);
        else if (until == 1) countdown = ("Tomorrow", Fill(content.CountdownLabel, fx) ?? "The event starts", false);
        else if (string.CompareOrdinal(today, last) <= 0) countdown = ("Today", "See the programme for what's on now", true);

        // Team and hotels (staff handbook only)
        var team = e.Staff.Where(p => TeamGroups.Contains(p.Group) && p.Status != AttendanceStatus.Declined).ToList();
        bool IsLead(EventStaff p) => p.EventRole?.Contains("lead", StringComparison.OrdinalIgnoreCase) == true;
        var hotels = new List<HotelCard>();
        if (staff)
            foreach (var h in e.Hotels.OrderBy(h => h.Name))
            {
                var times = string.Join(" · ", new[] { e.HotelCheckInTime is { } i ? $"Check-in from {i}" : null, e.HotelCheckOutTime is { } o ? $"check-out by {o}" : null }.OfType<string>());
                hotels.Add(new(h.Role ?? "Hotel", h.Name, h.Address, times.Length > 0 ? times : null,
                    e.Staff.Where(p => p.HotelId == h.Id && p.Status != AttendanceStatus.Declined).Select(p => p.Name).Order().ToList(),
                    GoogleMaps(string.Join(", ", new[] { h.Name, h.Address }.OfType<string>())), FromEvent: true));
            }
        foreach (var h in content.Hotels)
        {
            var name = Fill(h.Name, fx)!;
            var address = Fill(h.Address, fx);
            hotels.Add(new(Fill(h.Who, fx), name, address, Fill(h.Note, fx), [], GoogleMaps(string.Join(", ", new[] { name, address }.OfType<string>()))));
        }
        var mapLinks = new List<(string, string)>();
        if (venue is not null) mapLinks.Add(("Venue", GoogleMaps(string.Join(", ", new[] { venue.Name, venueAddress }.OfType<string>()))));
        foreach (var h in hotels.Where(h => h.Name != venue?.Name).Take(3)) mapLinks.Add((h.Name, h.MapUrl));

        // At a glance: when and where from the event, then the guide's own facts
        var glance = new List<GuideFact>
        {
            new() { K = "When", V = e.DatesTbc ? "[Dates to be decided]" : DayRange(first, last), S = staff && days.Any(d => d.SetupDay) && conferenceDays.Count > 0
                ? $"Conference {conferenceDays[0].Name} to {conferenceDays[^1].Name}; set-up before" : conferenceDays.Count > 1 ? $"{conferenceDays.Count} days" : null },
            new() { K = "Where", V = e.IsVirtual ? "Online" : venue?.Name ?? e.City ?? "[Venue]", S = venueAddress },
        };
        if (staff && e.ExpectedAttendees is > 0) glance.Add(new() { K = "Delegates", V = $"About {e.ExpectedAttendees}" });
        if (staff && hotels.Count > 0 && e.Hotels.Count > 0) glance.Add(new() { K = e.Hotels.Count == 1 ? "Staff hotel" : "Staff hotels", V = e.Hotels.Count == 1 ? e.Hotels[0].Name : $"{e.Hotels.Count} hotels", S = e.Hotels.Count == 1 ? e.Hotels[0].Address : "See Travel & hotels" });
        glance.AddRange(content.Glance.Select(g => new GuideFact { K = Fill(g.K, fx), V = Fill(g.V, fx), S = Fill(g.S, fx) }));

        // Speakers on the sessions this guide shows, in order of first appearance
        var speakerCards = new List<SpeakerCard>();
        foreach (var d in days)
            foreach (var s in e.Sessions.Where(s => Shows(s, kind) && Tz.DayKey(s.StartsAt, tz) == d.Date).OrderBy(s => s.StartsAt))
                foreach (var sp in s.Speakers.Select(x => x.Speaker).OfType<Speaker>())
                {
                    var card = speakerCards.FirstOrDefault(c => c.Id == sp.Id);
                    if (card is null)
                    {
                        card = new(sp.Id, sp.Name, string.Join(" · ", new[] { sp.Title, sp.Organisation }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } r ? r : null,
                            sp.Bio, ProfilePhoto.Display(sp.PhotoUrl), []);
                        speakerCards.Add(card);
                    }
                    card.Sessions.Add(($"{d.Name[..3]} {Tz.Time(s.StartsAt, tz)}", s.Title));
                }

        // Duties and the team (staff handbook)
        // The jobs on the day, without names against them
        var duties = content.Duties.Select(d => new GuideDuty { What = Fill(d.What, fx), Where = Fill(d.Where, fx) }).ToList();
        var allDays = days.Select(d => d.Date).ToList();
        string? DaysOf(EventStaff p)
        {
            var map = PlanCalculator.Map(p.Days);
            var yes = allDays.Where(k => map.TryGetValue(k, out var v) && v == "YES").Select(k => FromKey(k).ToString("ddd", GB)).ToList();
            return yes.Count == 0 ? null : yes.Count == allDays.Count ? "Every day" : string.Join(", ", yes);
        }
        var teamCards = staff ? team.OrderByDescending(IsLead).ThenBy(p => p.Name)
            .Select(p => new TeamMember(p.Name, DaysOf(p), IsLead(p))).ToList() : [];

        // Contacts: event leads and the venue from the event (staff handbook), then the guide's own
        var contacts = new List<GuideContact>();
        if (staff)
        {
            foreach (var p in team.Where(IsLead).OrderBy(p => p.Name))
            {
                var user = p.UserId is not null ? users.GetValueOrDefault(p.UserId) : null;
                contacts.Add(new() { Name = p.Name, Role = p.EventRole, Lines = new[] { user?.Phone, user?.Email }.OfType<string>().Where(x => x.Length > 0).ToList() });
            }
            if (venue is not null && (venue.ContactName is not null || venue.ContactPhone is not null))
                contacts.Add(new() { Name = venue.ContactName ?? venue.Name, Role = $"{venue.Name} · venue contact",
                    Lines = new[] { venue.ContactPhone, venue.ContactEmail }.OfType<string>().Where(x => x.Length > 0).ToList() });
        }
        contacts.AddRange(content.Contacts.Select(c => new GuideContact { Name = Fill(c.Name, fx), Role = Fill(c.Role, fx), Lines = c.Lines }));

        var practical = content.Practical.Select(n => Fill(n, fx)).ToList();
        if (staff && venue?.WifiInfo is { Length: > 0 } wifi && !practical.Any(n => n.H?.Contains("wi-fi", StringComparison.OrdinalIgnoreCase) == true))
            practical.Add(new() { H = "Wi-Fi", B = wifi });

        // Downloads picked from the event's Files & notes
        var resources = new List<Resource>();
        foreach (var id in content.DocumentIds)
        {
            if (e.Documents.FirstOrDefault(d => d.Id == id) is not { } doc) continue;
            if (files.TryGetValue(doc.Id, out var f))
                resources.Add(new(doc.Name, Ext(f.FileName), Size(f.Bytes), fileUrl(doc), true));
            else if (Uri.TryCreate(doc.Url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http")
                resources.Add(new(doc.Name, Ext(u.AbsolutePath) is { Length: > 0 and <= 4 } x && x != "LINK" ? x : "LINK", null, doc.Url, false));
        }

        var tabs = new List<(string, string)> { ("overview", "Overview") };
        var setupDay = days.FirstOrDefault(d => d.SetupDay);
        var hasSetup = staff && (setupDay is not null || content.SetupNotes.Count > 0);
        if (hasSetup) tabs.Add(("setup", setupDay is null ? "Set-up" : $"{setupDay.Name} set-up"));
        if (days.Count > 0) tabs.Add(("programme", "Programme"));
        if (speakerCards.Count > 0) tabs.Add(("speakers", "Speakers"));
        if (staff) tabs.Add(("roles", "Roles"));
        tabs.Add(("travel", staff ? "Travel & hotels" : "Travel & map"));
        if (practical.Count > 0 || content.PracticalIntro is not null) tabs.Add(("practical", "Practical"));
        if (resources.Count > 0) tabs.Add(("resources", "Resources"));
        tabs.Add(("contacts", "Contacts"));

        string Hotels() => string.Join(", ", e.Hotels.OrderBy(h => h.Name).Take(2).Select(h => h.Name)) + (e.Hotels.Count > 2 ? $" + {e.Hotels.Count - 2} more" : "");
        var venueLine = staff
            ? string.Join(" · ", new[] { venue is null ? null : $"Venue: {venue.Name}", e.Hotels.Count > 0 ? $"Staff hotel: {Hotels()}" : null }.OfType<string>())
            : e.IsVirtual ? "Online" : string.Join(", ", new[] { venue?.Name, venue?.Address ?? e.City }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var a = FromKey(first); var b = FromKey(last);
        var datesLine = first == last ? a.ToString("dddd d MMMM yyyy", GB) : $"{a.ToString(a.Month == b.Month ? "ddd d" : "ddd d MMMM", GB)} – {b.ToString("ddd d MMMM yyyy", GB)}";
        var accent = e.CoverColour is not null && Regex.IsMatch(e.CoverColour, "^#[0-9a-fA-F]{6}$") ? e.CoverColour : null;

        return new GuideView(kind, e.Name, Fill(content.Theme, fx), GuideKinds.Tag(kind), datesLine, venueLine, accent, tabs,
            e.City is { Length: > 0 } city ? $"Welcome to {city}" : "Welcome", Fill(content.Welcome, fx), Fill(content.WelcomeContact, fx), countdown,
            glance, content.KeyTimes.Select(k => new GuideTime { D = Fill(k.D, fx), T = k.T, S = Fill(k.S, fx), Hot = k.Hot }).ToList(),
            setupDay is null ? "Set-up" : $"{setupDay.Name} set-up", Fill(content.SetupIntro, fx), content.SetupNotes.Select(n => Fill(n, fx)).ToList(),
            days, $"Times in {Tz.City(tz)} time. Agenda subject to change.",
            speakerCards,
            Fill(content.RolesIntro, fx), duties, content.Expect.Select(n => Fill(n, fx)).ToList(), teamCards,
            Fill(content.TravelIntro, fx), content.Journey.Select(j => new GuideStep { Label = Fill(j.Label, fx), Detail = Fill(j.Detail, fx), Leg = j.Leg }).ToList(),
            content.FromAirport.Select(x => Fill(x, fx)!).ToList(), content.GoingHome.Select(x => Fill(x, fx)!).ToList(),
            staff ? "Where you stay" : hotels.Count == 1 ? "Your hotel" : "Where to stay", hotels, Fill(content.HotelNote, fx), mapLinks,
            Fill(content.PracticalIntro, fx), practical,
            Fill(content.ResourcesIntro, fx), resources,
            contacts, content.EmergencyNumber ?? fx.Emergency.Number, Fill(content.EmergencyNote, fx) ?? (content.EmergencyNumber is null ? fx.Emergency.Note + (staff ? " Then call an event lead." : "") : null),
            Fill(content.Footer, fx) ?? $"{e.Name} · {GuideKinds.Name(kind)}", tz, GuideColours.Clean(content.Colours));
    }

    private static string Ext(string name)
    {
        var x = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        return x.Length is > 0 and <= 4 ? x : "FILE";
    }

    private static string Size(long bytes) => bytes >= 1_000_000 ? $"{bytes / 1_000_000.0:0.0} MB" : $"{Math.Max(1, bytes / 1000)} KB";

    // Guide text as HTML: encoded, [like this] shown as a "To confirm" chip, emails and web addresses made into links
    private static readonly Regex Bracket = new(@"\[([^\]\n]{1,200})\]");
    private static readonly Regex LinkLike = new(@"(?<![\w@/.-])((?:https?://[^\s<]+[^\s<.,;:!?)])|(?:[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}))");

    public static HtmlString Rich(string? text)
    {
        if (string.IsNullOrEmpty(text)) return HtmlString.Empty;
        var html = WebUtility.HtmlEncode(text);
        html = LinkLike.Replace(html, m =>
        {
            var v = m.Groups[1].Value;
            return v.Contains('@') && !v.StartsWith("http", StringComparison.Ordinal)
                ? $"<a href=\"mailto:{v}\">{v}</a>"
                : $"<a href=\"{v}\" target=\"_blank\" rel=\"noopener\">{v}</a>";
        });
        html = Bracket.Replace(html, m => $"<span class=\"tbc\" title=\"{m.Groups[1].Value}\">To confirm</span>");
        return new HtmlString(html.Replace("\n", "<br>"));
    }

    // How many "To confirm" chips the guide shows: [brackets] in its text, and words with nothing behind them yet
    public static int Unconfirmed(GuideContent c, GuideFacts? f = null) => c.Texts().Sum(t => Bracket.Matches(f?.Fill(t) ?? t).Count);
}
