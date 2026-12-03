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
}
