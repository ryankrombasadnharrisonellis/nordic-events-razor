using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Tests;

public class TimeZoneTests
{
    private const string Cph = "Europe/Copenhagen";
    private static DateTime U(string s) => DateTime.SpecifyKind(DateTime.Parse(s), DateTimeKind.Utc);
    private static DateTime L(string s) => DateTime.SpecifyKind(DateTime.Parse(s), DateTimeKind.Unspecified);

    [Fact] public void WinterAndSummerOffsets()
    {
        Assert.Equal(U("2027-01-15T08:00:00"), Tz.ToUtc(L("2027-01-15T09:00"), Cph));
        Assert.Equal(U("2027-07-15T07:00:00"), Tz.ToUtc(L("2027-07-15T09:00"), Cph));
        Assert.Equal("08:00", Tz.Time(U("2027-01-15T07:00:00"), Cph)); // the demo conference's start
    }

    [Fact] public void SkippedTimeMovesForward() =>
        Assert.Equal("03:30", Tz.Time(Tz.ToUtc(L("2027-03-28T02:30"), Cph), Cph));

    [Fact] public void RepeatedTimeTakesTheFirst() =>
        Assert.Equal(U("2027-10-31T00:30:00"), Tz.ToUtc(L("2027-10-31T02:30"), Cph));

    [Fact] public void DayKeysUseTheEventZone()
    {
        Assert.Equal("2027-07-15", Tz.DayKey(U("2027-07-14T22:30:00"), Cph));
        Assert.Equal("2027-07-14", Tz.DayKey(U("2027-07-14T22:30:00"), "Europe/London"));
        Assert.Equal("09:00", Tz.Time(U("2027-01-01T09:00:00"), "Not/AZone")); // unknown zone → UTC
    }
}

public class AccessTests
{
    [Fact] public void AdminsAndManagersHaveFullAccess()
    {
        Assert.True(Access.From(Role.Admin, null).Full);
        Assert.True(Access.From(Role.EventManager, new EventAccess { Areas = """{"budget":"hidden"}""" }).Money);
    }

    [Fact] public void OwnerHasFullAccessUnlessViewer()
    {
        Assert.True(Access.From(Role.Staff, null, isOwner: true).Full);
        Assert.False(Access.From(Role.Viewer, null, isOwner: true).Full);
    }

    [Fact] public void CustomGrantHidesAreasAndMoney()
    {
        var r = Access.From(Role.Staff, new EventAccess { Areas = """{"attendees":"hidden","budget":"hidden","tasks":"edit","bogus":"edit"}""" });
        Assert.True(r.Custom);
        Assert.False(r.Sees("attendees"));
        Assert.False(r.Money);
        Assert.True(r.Edits("tasks"));
        Assert.True(r.Sees("food")); // missing areas are view-only
        Assert.False(r.Edits("food"));
        Assert.False(r.Areas.ContainsKey("bogus"));
    }

    [Fact] public void BrokenJsonFallsBackToViewOnly() =>
        Assert.All(Access.CleanAreas("not json").Values, l => Assert.Equal(Level.View, l));

    [Fact] public void DeskNeedsAttendeesEditOnACustomGrant()
    {
        var staff = new CurrentUser("u", "Tom", Role.Staff, null);
        Assert.True(Access.CanRunDesk(staff, Access.From(Role.Staff, null)));
        Assert.False(Access.CanRunDesk(staff, Access.From(Role.Staff, new EventAccess { Areas = """{"attendees":"view"}""" })));
        var finance = new CurrentUser("f", "Laura", Role.Finance, null);
        Assert.False(Access.CanRunDesk(finance, Access.From(Role.Finance, null)));
    }
}

public class NamingTests
{
    [Theory]
    [InlineData("PostEvent", "POST_EVENT")]
    [InlineData("CheckedIn", "CHECKED_IN")]
    [InlineData("Foc", "FOC")]
    [InlineData("EventManager", "EVENT_MANAGER")]
    public void EnumNamesMatchTheDatabase(string clr, string db) => Assert.Equal(db, new UpperSnakeNameTranslator().TranslateMemberName(clr));

    [Fact] public void LabelsArePlainEnglish()
    {
        Assert.Equal("Post event", Fmt.Label(EventStatus.PostEvent));
        Assert.Equal("Recordings only", Fmt.Label(PaymentStatus.RecordingsOnly));
    }

    [Fact] public void IdsLookLikeCuidsAndDontRepeat()
    {
        var ids = Enumerable.Range(0, 2000).Select(_ => Ids.New()).ToList();
        Assert.All(ids, id => Assert.Matches("^c[0-9a-z]{24}$", id));
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Theory]
    [InlineData(48000, "GBP", "£48,000")]
    [InlineData(-900000, "DKK", "-DKK 900,000")]
    [InlineData(120, "EUR", "€120")]
    public void MoneyMatchesTheNodeApp(decimal v, string currency, string expected) => Assert.Equal(expected, Fmt.Money(v, currency));
}
