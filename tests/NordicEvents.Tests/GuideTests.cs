using NordicEvents.Web.Data;
using NordicEvents.Web.Services.Guides;
using Xunit;

namespace NordicEvents.Tests;

// Delegate guide and staff handbook rules, without a database
public class GuideTests
{
    private static Event Conference()
    {
        var e = new Event
        {
            Id = "e1", Name = "Nordic Conference Copenhagen 2027", City = "Copenhagen", Timezone = "Europe/Copenhagen",
            StartDate = new DateTime(2027, 1, 15, 8, 0, 0, DateTimeKind.Utc), EndDate = new DateTime(2027, 1, 16, 16, 0, 0, DateTimeKind.Utc),
            SetupDate = new DateTime(2027, 1, 14, 12, 0, 0, DateTimeKind.Utc),
            Venue = new Venue { Name = "Harbourside", Address = "Kalvebod Brygge 99", City = "Copenhagen", Country = "Denmark" },
        };
        e.Sessions =
        [
            new Session { Title = "Keynote", Type = SessionType.Keynote, StartsAt = new DateTime(2027, 1, 15, 8, 0, 0, DateTimeKind.Utc), EndsAt = new DateTime(2027, 1, 15, 9, 0, 0, DateTimeKind.Utc) },
            new Session { Title = "Staff briefing", Type = SessionType.Talk, IsPublic = false, StartsAt = new DateTime(2027, 1, 15, 7, 0, 0, DateTimeKind.Utc), EndsAt = new DateTime(2027, 1, 15, 7, 30, 0, DateTimeKind.Utc) },
            new Session { Title = "Stand build", Type = SessionType.Setup, StartsAt = new DateTime(2027, 1, 14, 14, 0, 0, DateTimeKind.Utc), EndsAt = new DateTime(2027, 1, 14, 17, 0, 0, DateTimeKind.Utc) },
        ];
        return e;
    }

    [Fact] public void DelegatesSeePublicSessionsOnlyAndNoSetUpDay()
    {
        var e = Conference();
        var delegateDays = GuideBuilder.ProgrammeDays(e, GuideKinds.Delegate);
        Assert.Equal(["2027-01-15", "2027-01-16"], delegateDays.Select(d => d.Date));
        Assert.Equal(["Keynote"], delegateDays.SelectMany(d => d.Sessions).Select(s => s.Title));
        var staffDays = GuideBuilder.ProgrammeDays(e, GuideKinds.Staff);
        Assert.True(staffDays[0].SetupDay);
        Assert.Equal(3, staffDays.SelectMany(d => d.Sessions).Count());
        Assert.Equal("09:00", delegateDays[0].Sessions[0].Time); // shown in Copenhagen time
    }

    [Fact] public void PlaceholdersFillFromTheEvent() =>
        Assert.Equal("Welcome to Copenhagen at Harbourside for Nordic Conference Copenhagen 2027",
            GuideBuilder.Fill("Welcome to {city} at {venue} for {event}", Conference()));

    [Fact] public void TextIsEncodedWithChipsAndLinks()
    {
        var html = GuideBuilder.Rich("<script>x</script> Mail events@nordicgroup.eu, see https://example.org. Wi-Fi: [password]").Value!;
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("<a href=\"mailto:events@nordicgroup.eu\">", html);
        Assert.Contains("<a href=\"https://example.org\"", html);
        Assert.Contains("<span class=\"tbc\" title=\"password\">To confirm</span>", html);
    }

    [Fact] public void SavingDropsEmptyRowsAndSplitsContactLines()
    {
        var c = new GuideContent
        {
            Practical = [new() { H = "Wi-Fi", B = "Guest" }, new(), new() { H = "  ", B = " " }],
            Contacts = [new() { Name = "Events Team", Lines = ["events@nordicgroup.eu\n+44 1580 201687\n"] }, new()],
            Days = [new() { Date = "2027-01-15" }, new() { Date = "2027-01-16", Notes = [new() { H = "Drinks" }] }],
        }.Clean();
        Assert.Single(c.Practical);
        Assert.Equal(["events@nordicgroup.eu", "+44 1580 201687"], Assert.Single(c.Contacts).Lines);
        Assert.Equal("2027-01-16", Assert.Single(c.Days).Date);
        Assert.Equal(c.ToJson(), GuideContent.Parse(c.ToJson()).ToJson());
    }

    [Fact] public void LinksAreLongAndRandom()
    {
        var tokens = Enumerable.Range(0, 200).Select(_ => GuideKinds.NewToken()).ToList();
        Assert.All(tokens, t => Assert.Matches("^[A-Za-z0-9_-]{24}$", t));
        Assert.Equal(200, tokens.Distinct().Count());
    }

    [Fact] public void NewGuidesStartFromTheTemplateWithTheEventsDays()
    {
        var c = GuideTemplates.Create(GuideKinds.Delegate, Conference());
        Assert.Contains(c.KeyTimes, k => k.S == "Keynote" && k.T == "09:00");
        Assert.Equal("2027-01-15", c.Days[0].Date);
        Assert.Equal("Harbourside", c.Hotels[0].Name);
        Assert.True(GuideBuilder.Unconfirmed(c) > 0); // city-specific bits wait as "To confirm"
    }

    [Fact]
    public void Section_colours_keep_known_sections_and_real_hex_only()
    {
        var c = new GuideContent { Colours = new() { ["travel"] = "#21994D", ["overview"] = "red", ["nowhere"] = "#000000", ["contacts"] = "#fff;background:url(x)" } }.Clean();
        Assert.Equal(new Dictionary<string, string> { ["travel"] = "#21994d" }, c.Colours);
        Assert.Null(GuideColours.Style("javascript:alert(1)"));
    }

    [Fact]
    public void Light_section_colours_are_deepened_for_readable_text()
    {
        // Nordic Blue is already readable on white: kept as it is, with the same tints as guide.css
        Assert.StartsWith("--headline:#00769f;", GuideColours.Style("#00769f"));
        Assert.Contains("--tint-10:#e6f1f5", GuideColours.Style("#00769f"));
        // Dubai yellow: headings and fills deepened; the soft tint stays yellow
        var yellow = GuideColours.Style("#fad860")!;
        Assert.DoesNotContain("--headline:#fad860", yellow);
        Assert.Contains("--tint-10:#fefbef", yellow);
    }

    // ── Filled in for you (9 Dec): venue Getting there, event settings, agenda, country ──

    private static GuideFacts Facts(Event e, VenueTravel? t = null) => GuideFacts.For(e, t);

    [Fact] public void TravelWordsFillFromTheVenueOrWaitAsChips()
    {
        var e = Conference();
        Assert.Equal("Take a train to Central Station. It takes [How long].", Facts(e).Fill("Take a train to {station}. It takes {trainTime}."));
        var t = new VenueTravel { Station = "Copenhagen Central Station", TrainMinutes = 14, WalkMinutes = 8, Terminal = "Terminal 3" };
        var f = Facts(e, t);
        Assert.Equal("Take a train to Copenhagen Central Station. It takes 14 minutes.", f.Fill("Take a train to {station}. It takes {trainTime}."));
        Assert.Equal("About 22 minutes from the airport to the venue.", f.Fill("{doorToDoor}"));
        Assert.Equal("8 minutes' walk from Copenhagen Central Station.", f.Fill("{fromStation}"));
        Assert.Equal("{unknown} stays", f.Fill("{unknown} stays"));
    }

    [Fact] public void EventWordsComeFromSettingsAndTheAgenda()
    {
        var e = Conference();
        e.HotelCheckOutTime = "11:00";
        e.Sessions.Add(new Session { Title = "Staff dinner", Room = "Restaurant Kanalen", IsPublic = false, Type = SessionType.Meal,
            StartsAt = new DateTime(2027, 1, 14, 18, 30, 0, DateTimeKind.Utc), EndsAt = new DateTime(2027, 1, 14, 21, 0, 0, DateTimeKind.Utc) });
        var f = Facts(e);
        // Staff briefing at 07:00 UTC = 08:00 in Copenhagen; staff there 15 minutes before
        Assert.Equal("All staff at the venue by 07:45 for the briefing at 08:00.", f.Fill("All staff at the venue by {staffArrive} for the briefing at {briefing}."));
        Assert.Equal("Check out by 11:00", f.Fill("Check out by {checkout}"));
        Assert.Equal("Thursday at 19:30, Restaurant Kanalen", f.Fill("{staffDinner}"));
    }

    [Fact] public void EmergencyNumberFollowsTheCountry()
    {
        Assert.Equal("999", GuideFacts.EmergencyFor("United Kingdom").Number);
        Assert.Equal("112", GuideFacts.EmergencyFor("Denmark").Number);
        var e = Conference();
        var staff = GuideBuilder.Build(e, GuideKinds.Staff, GuideTemplates.Create(GuideKinds.Staff, e), new Dictionary<string, User>(),
            new Dictionary<string, (string, long)>(), _ => "", DateTime.UtcNow);
        Assert.Equal("112", staff.EmergencyNumber);
        Assert.EndsWith("Then call an event lead.", staff.EmergencyNote);
        e.Venue!.Country = "UK";
        var uk = GuideBuilder.Build(e, GuideKinds.Delegate, GuideTemplates.Create(GuideKinds.Delegate, e), new Dictionary<string, User>(),
            new Dictionary<string, (string, long)>(), _ => "", DateTime.UtcNow);
        Assert.Equal("999", uk.EmergencyNumber);
    }

    [Fact] public void TheGuideFillsItselfInOnceTheDetailsAreAdded()
    {
        var e = Conference();
        e.HotelCheckOutTime = "12:00";
        e.Sessions.Add(new Session { Title = "Staff dinner", Room = "Kanalen", Type = SessionType.Meal, StartsAt = new DateTime(2027, 1, 14, 18, 0, 0, DateTimeKind.Utc), EndsAt = new DateTime(2027, 1, 14, 20, 0, 0, DateTimeKind.Utc) });
        var full = new VenueTravel { Airport = "Copenhagen Airport", Terminal = "Terminal 3", Station = "Copenhagen Central Station", TrainMinutes = 14, TrainEvery = "every 10 minutes",
            Fare = "about DKK 36", TransportApp = "the DOT Tickets app", WalkMinutes = 8, Luggage = "Free cloakroom by the entrance.", Exhibition = "Ground floor foyer", Paying = "Cards everywhere." };
        foreach (var kind in GuideKinds.All)
        {
            var c = GuideTemplates.Create(kind, e);
            Assert.True(GuideBuilder.Unconfirmed(c, Facts(e)) > GuideBuilder.Unconfirmed(c, Facts(e, full)));
            // Only the weather is left to write by hand
            Assert.Equal(1, GuideBuilder.Unconfirmed(c, Facts(e, full)));
        }
    }

    [Fact] public void OldGuidesPickUpTheWordsWhereTheChipsWereUntouched()
    {
        var old = """
            {"travelIntro":"The easiest way from the airport is the train to the central station, then a short walk to your hotel. [Door-to-door time]",
             "journey":[{"label":"Airport","detail":"[Terminal]"},{"label":"Train","detail":"[Minutes · fare]","leg":true},{"label":"Central Station","detail":"{city}"},{"label":"Walk","detail":"[Minutes]","leg":true},{"label":"{venue}","detail":"The venue"}],
             "glance":[{"k":"Exhibition","v":"[Where the stands are]"},{"k":"Wi-Fi","v":"[Network]"}],
             "days":[{"date":"2027-01-16","notes":[{"h":"Checking out","b":"Check out of your hotel in the morning and bring your luggage with you. [Luggage storage at the venue]"}]}],
             "emergencyNumber":"112","emergencyNote":"Free from any phone in the EU. In the UK, call 999."}
            """;
        var c = GuideContent.Parse(old);
        Assert.Equal("The easiest way from the airport is the train to {station}, then a short walk. {doorToDoor}", c.TravelIntro);
        Assert.Equal("{terminal}", c.Journey[0].Detail);
        Assert.Equal("{exhibition}", c.Glance[0].V);
        Assert.Equal("[Network]", c.Glance[1].V); // the team's own chips stay
        Assert.Equal("Check out of your hotel by {checkout} and bring your luggage with you. {luggage}", c.Days[0].Notes[0].B);
        Assert.Null(c.EmergencyNumber);
    }
}
