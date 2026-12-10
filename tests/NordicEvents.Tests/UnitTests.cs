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
    private static EventRights With(params (string Area, Level Level)[] areas) =>
        new(false, Access.Areas.ToDictionary(a => a.Key, a => areas.FirstOrDefault(x => x.Area == a.Key) is { Area: not null } x ? x.Level : Level.View));

    [Fact] public void AdminsAndManagersHaveFullAccess()
    {
        Assert.True(Access.From(Role.Admin).Full);
        Assert.True(Access.From(Role.EventManager).Money);
    }

    [Fact] public void EventLeadHasFullAccessUnlessViewer()
    {
        Assert.True(Access.From(Role.Staff, isOwner: true).Full);
        Assert.False(Access.From(Role.Viewer, isOwner: true).Full);
    }

    // One table, like the Design & Marketing Hub's: every role that isn't full is in it, with a level for every tab
    [Fact] public void TheTableCoversEveryRoleAndTab()
    {
        Assert.Equal(Enum.GetValues<Role>().Except(Access.FullRoles).Order(), WhoSeesWhat.Listed.Order());
        foreach (var role in WhoSeesWhat.Listed)
            Assert.Equal(Access.Areas.Select(a => a.Key).Order(), WhoSeesWhat.Tabs[role].Keys.Order());
    }

    [Fact] public void ViewersChangeNothing() =>
        Assert.All(WhoSeesWhat.Tabs[Role.Viewer].Values, c => Assert.NotEqual(Level.Edit, c.Level));

    [Fact] public void RightsComeFromTheTable()
    {
        Assert.True(Access.From(Role.Staff).Edits("kit"));
        Assert.False(Access.From(Role.Staff).Edits("budget"));
        Assert.True(Access.From(Role.Finance).Edits("budget"));
        Assert.False(Access.From(Role.Finance).Edits("kit"));
    }

    [Fact] public void MoneyFollowsTheBudgetTab()
    {
        Assert.False(With(("budget", Level.Hidden)).Money);
        Assert.True(With().Money);
    }

    [Fact] public void OnlyAdminsSeeReports() =>
        Assert.Equal([Role.Admin], Enum.GetValues<Role>().Where(Access.CanSeeReports));

    [Fact] public void StaffMarkBadgesWhereTheySeeAttendees()
    {
        var staff = new CurrentUser("u", "Tom", Role.Staff, null);
        Assert.True(Access.CanMarkBadges(staff, Access.From(Role.Staff)));
        Assert.False(Access.CanMarkBadges(staff, With(("attendees", Level.Hidden))));
        var finance = new CurrentUser("f", "Laura", Role.Finance, null);
        Assert.False(Access.CanMarkBadges(finance, Access.From(Role.Finance)));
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

public class EventWriterTests
{
    // Expected values are the Node app's slugify output for the same names
    [Theory]
    [InlineData("Nordic Conference København 2027", "nordic-conference-k-benhavn-2027")]
    [InlineData("  Ølgod & Århus — Masterclass!! ", "lgod-arhus-masterclass")]
    [InlineData("dnalife Nutrigenomics Masterclass Dublin", "dnalife-nutrigenomics-masterclass-dublin")]
    [InlineData("!!!", "event")]
    public void SlugsMatchTheNodeApp(string name, string slug) => Assert.Equal(slug, NordicEvents.Web.Services.EventWriter.Slugify(name));

    [Fact] public void LongNamesAreCutAt60() => Assert.Equal(60, NordicEvents.Web.Services.EventWriter.Slugify(new string('A', 70)).Length);

    [Fact]
    public void ChecklistStepsBecomeTasksAndLateOnesAreDueToday()
    {
        DateTime U(string s) => DateTime.SpecifyKind(DateTime.Parse(s), DateTimeKind.Utc);
        var items = new[]
        {
            new ChecklistTemplateItem { Title = "Book venue", DaysFromStart = -60, SortOrder = 2 },
            new ChecklistTemplateItem { Title = "Send programme", DaysFromStart = -7, SortOrder = 1 },
            new ChecklistTemplateItem { Title = "Follow up leads", DaysFromStart = 3, SortOrder = 3 },
        };
        var (tasks, late) = NordicEvents.Web.Services.EventWriter.TasksFromTemplate(items, U("2027-01-15T08:00:00"), U("2027-01-17T15:00:00"), U("2026-12-01T10:00:00"));
        Assert.Equal(["Send programme", "Book venue", "Follow up leads"], tasks.Select(t => t.Title));
        Assert.Equal([0, 1, 2], tasks.Select(t => t.SortOrder));
        Assert.Equal(U("2027-01-08T08:00:00"), tasks[0].DueDate);           // 7 days before the start
        Assert.Equal(U("2026-12-01T12:00:00"), tasks[1].DueDate);           // 16 Nov has passed → today, midday
        Assert.Equal("Planned for 16 Nov 2026; moved to today because the event was created after that date.", tasks[1].Description);
        Assert.Equal(U("2027-01-20T15:00:00"), tasks[2].DueDate);           // 3 days after the end
        Assert.Equal(1, late);
    }
}

// An event created before its dates or venue are decided
public class UndecidedEventTests
{
    [Fact] public void UndatedEventShowsDatesToBeDecided()
    {
        var e = new Event { StartDate = Event.DatesTbcDay, EndDate = Event.DatesTbcDay };
        Assert.True(e.DatesTbc);
        Assert.Equal("Dates to be decided", Fmt.Range(e.StartDate, e.EndDate));
        var dated = new Event { StartDate = new DateTime(2027, 3, 10, 9, 0, 0, DateTimeKind.Utc), EndDate = new DateTime(2027, 3, 11, 17, 0, 0, DateTimeKind.Utc) };
        Assert.False(dated.DatesTbc);
        Assert.Equal("10 Mar – 11 Mar 2027", Fmt.Range(dated.StartDate, dated.EndDate));
    }

    [Fact] public void NoVenueShowsVenueToBeDecided()
    {
        Assert.Equal("Venue to be decided", EventView.Where(new Event()));
        Assert.Equal("Online", EventView.Where(new Event { IsVirtual = true }));
        Assert.Equal("Oslo", EventView.Where(new Event { City = "Oslo" }));
    }

    [Fact] public void UndatedEventFormHasEmptyDates()
    {
        var input = NordicEvents.Web.Services.EventInput.From(new Event { Name = "Idea", StartDate = Event.DatesTbcDay, EndDate = Event.DatesTbcDay });
        Assert.Null(input.StartDate);
        Assert.Null(input.EndDate);
        Assert.Equal("09:00", input.StartTime);
    }
}

// Tasks of an event without dates wait, each remembering when it falls
public class WaitingTaskTests
{
    private static DateTime U(string s) => DateTime.SpecifyKind(DateTime.Parse(s), DateTimeKind.Utc);

    [Fact] public void UndatedChecklistTasksWaitWithTheirOffset()
    {
        var items = new[]
        {
            new ChecklistTemplateItem { Title = "Book venue", DaysFromStart = -120, SortOrder = 1 },
            new ChecklistTemplateItem { Title = "On the day", DaysFromStart = 0, SortOrder = 2 },
            new ChecklistTemplateItem { Title = "Follow up", DaysFromStart = 1, SortOrder = 3 },
        };
        var (tasks, late) = NordicEvents.Web.Services.EventWriter.TasksFromTemplate(items, Event.DatesTbcDay, Event.DatesTbcDay, U("2026-12-02T10:00:00"));
        Assert.Equal(0, late);
        Assert.All(tasks, t => Assert.Null(t.DueDate));
        Assert.Equal("Gets its due date when the event's dates are decided (120 days before the start).", tasks[0].Description);
        Assert.Equal("Gets its due date when the event's dates are decided (on the start day).", tasks[1].Description);
        Assert.Equal("Gets its due date when the event's dates are decided (1 day after the end).", tasks[2].Description);
    }

    [Fact] public void WaitingNoteReadsBackWithTheTaskText()
    {
        var note = NordicEvents.Web.Services.EventWriter.WaitingNote(false, -30, "Ask for the AV list");
        Assert.Equal((false, -30, "Ask for the AV list"), NordicEvents.Web.Services.EventWriter.ParseWaiting(note));
        // A note edited in the browser comes back with Windows line breaks
        Assert.Equal((true, 3, "Line"), NordicEvents.Web.Services.EventWriter.ParseWaiting("Gets its due date when the event's dates are decided (3 days after the end).\r\n\r\nLine"));
        Assert.Equal((false, 0, (string?)null), NordicEvents.Web.Services.EventWriter.ParseWaiting("Gets its due date when the event's dates are decided (on the start day)."));
        Assert.Null(NordicEvents.Web.Services.EventWriter.ParseWaiting("Ask for the AV list"));
    }

    [Fact] public void UndatedEventBooksNoStockUntilKitIsSent()
    {
        var window = typeof(NordicEvents.Web.Services.MaterialBookings).GetMethod("BookingWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var e = new Event { StartDate = Event.DatesTbcDay, EndDate = Event.DatesTbcDay, ShipBy = U("2027-03-01T09:00:00") };
        Assert.Null(window.Invoke(null, [e, KitStatus.Requested]));
        Assert.NotNull(window.Invoke(null, [e, KitStatus.Shipped])); // what has been sent still holds stock
        var dated = new Event { StartDate = U("2027-03-10T09:00:00"), EndDate = U("2027-03-11T17:00:00") };
        Assert.NotNull(window.Invoke(null, [dated, KitStatus.Requested]));
    }

    [Fact] public void UndatedEventHasNoDaysAndShowsTbc()
    {
        var e = new Event { StartDate = Event.DatesTbcDay, EndDate = Event.DatesTbcDay, Timezone = "America/Los_Angeles" };
        Assert.Empty(NordicEvents.Web.Planning.PlanCalculator.EventDays(e));
        Assert.Empty(NordicEvents.Web.Planning.PlanCalculator.EventNights(e));
        Assert.Equal("Dates TBC", Fmt.DayMonth(e.StartDate));
        Assert.Equal("Dates TBC", Fmt.Date(Tz.Local(e.StartDate, e.Timezone))); // any time zone
    }
}

public class LabelTests
{
    [Fact] public void TaskStatusReadsAsWords()
    {
        Assert.Equal("To do", Fmt.Label(NordicEvents.Web.Data.TaskStatus.Todo));
        Assert.Equal("In progress", Fmt.Label(NordicEvents.Web.Data.TaskStatus.InProgress));
        Assert.Equal("Post event", Fmt.Label(EventStatus.PostEvent));
    }
}
