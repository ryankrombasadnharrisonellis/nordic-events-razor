using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Tests;

// The record engine's rules (records.js parseValue / checkPerms), without a database
public class RecordTests
{
    private static readonly Event Cph = new() { Timezone = "Europe/Copenhagen", Currency = "DKK", StartDate = new DateTime(2027, 1, 15, 8, 0, 0, DateTimeKind.Utc), EndDate = new DateTime(2027, 1, 17, 16, 0, 0, DateTimeKind.Utc) };
    private static object? P(Field f, params string[] raw) => RecordService.ParseValue(f, raw, Cph);

    [Fact] public void DatesAreSavedAtMiddayUtc() =>
        Assert.Equal(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc), P(new Field { Name = "dueDate", Label = "Due", Type = FieldType.Date }, "2026-12-20"));

    [Fact] public void TimesInTheEventZoneBecomeUtc() =>
        Assert.Equal(new DateTime(2027, 1, 15, 8, 0, 0, DateTimeKind.Utc), P(new Field { Name = "startsAt", Label = "Starts", Type = FieldType.DateTime, EventZone = true }, "2027-01-15T09:00"));

    [Fact] public void PercentagesAreStoredAsShares()
    {
        var f = new Field { Name = "vatRate", Label = "VAT rate %", Type = FieldType.Pct };
        Assert.Equal(0.25m, P(f, "25"));
        Assert.Null(P(f, ""));
        Assert.Equal("VAT rate % must be between 0% and 100%", Assert.Throws<UserError>(() => P(f, "120")).Message);
    }

    [Fact] public void NumbersAreCheckedWithTheNodeMessages()
    {
        Assert.Equal("Headcount must be a whole number of 1 or more", Assert.Throws<UserError>(() => P(new Field { Name = "headcount", Label = "Headcount", Type = FieldType.Int, Min = 1 }, "0")).Message);
        Assert.Equal("Cost must be an amount of 0 or more", Assert.Throws<UserError>(() => P(new Field { Name = "cost", Label = "Cost", Type = FieldType.Money }, "-5")).Message);
    }

    [Fact] public void EnumsTakeTheDatabaseSpelling()
    {
        Assert.Equal(PaymentStatus.RecordingsOnly, P(Field.Of<PaymentStatus>("payment", "Payment"), "RECORDINGS_ONLY"));
        Assert.Equal("Pick a valid payment", Assert.Throws<UserError>(() => P(Field.Of<PaymentStatus>("payment", "Payment"), "FREE")).Message);
    }

    [Fact] public void DayGridsBecomeJsonAndRejectJunk()
    {
        var f = new Field { Name = "days", Label = "Days", Type = FieldType.DayMap };
        Assert.Equal("{\"2027-01-15\":\"YES\",\"2027-01-16\":\"NO\"}", P(f, "2027-01-15=YES", "2027-01-16=NO"));
        Assert.Throws<UserError>(() => P(f, "2027-01-15=MAYBE"));
    }

    private static readonly CurrentUser Tom = new("tom", "Tom", Role.Staff, null);
    private static readonly CurrentUser Laura = new("laura", "Laura", Role.Finance, null);
    private static readonly CurrentUser Board = new("viewer", "Board", Role.Viewer, null);
    private static EventRights Usual(Role r) => Access.From(r, null);
    private static EventTask TaskOwnedBy(string id) => new() { Owners = [new TaskOwner { UserId = id, User = new User { Id = id } }] };

    [Fact] public void StaffWorkOnTheirOwnTasksOnly()
    {
        Assert.True(RecordService.CanOpen(Kinds.Tasks, Tom, Usual(Role.Staff), TaskOwnedBy("tom")));
        Assert.False(RecordService.CanOpen(Kinds.Tasks, Tom, Usual(Role.Staff), TaskOwnedBy("someone")));
        Assert.True(RecordService.CanOpen(Kinds.Tasks, Tom, Usual(Role.Staff), null)); // may add (as owner)
        Assert.Equal(Rule.Own, RecordService.RuleFor(Kinds.Tasks, Tom, Usual(Role.Staff)));
    }

    [Fact] public void StaffAddWalkInsButNotDelegates()
    {
        Assert.True(RecordService.CanOpen(Kinds.WalkIn, Tom, Usual(Role.Staff), null));
        Assert.False(RecordService.CanOpen(Kinds.Attendees, Tom, Usual(Role.Staff), null));
    }

    [Fact] public void FinanceChangesPaymentFieldsAndCostLines()
    {
        Assert.Equal(Rule.Fields, RecordService.RuleFor(Kinds.Attendees, Laura, Usual(Role.Finance)));
        Assert.True(RecordService.CanOpen(Kinds.Attendees, Laura, Usual(Role.Finance), new Attendee()));
        Assert.False(RecordService.CanOpen(Kinds.Attendees, Laura, Usual(Role.Finance), null));
        Assert.Equal(Rule.All, RecordService.RuleFor(Kinds.BudgetLines, Laura, Usual(Role.Finance)));
        Assert.False(RecordService.MayDelete(Kinds.Attendees, Laura, Usual(Role.Finance), new Attendee()));
    }

    [Fact] public void ViewersChangeNothingUnlessAGrantSaysSo()
    {
        Assert.Equal(Rule.None, RecordService.RuleFor(Kinds.Tasks, Board, Usual(Role.Viewer)));
        var grant = Access.From(Role.Viewer, new EventAccess { Areas = "{\"tasks\":\"edit\"}" });
        Assert.Equal(Rule.All, RecordService.RuleFor(Kinds.Tasks, Board, grant));
    }

    [Fact] public void ViewOnACustomGrantStillAllowsOwnTasks()
    {
        var grant = Access.From(Role.Staff, new EventAccess { Areas = "{\"tasks\":\"view\",\"attendees\":\"hidden\"}" });
        Assert.True(RecordService.CanOpen(Kinds.Tasks, Tom, grant, TaskOwnedBy("tom")));
        Assert.False(RecordService.MayDelete(Kinds.Tasks, Tom, grant, TaskOwnedBy("tom"))); // view never removes
        Assert.False(RecordService.CanOpen(Kinds.WalkIn, Tom, grant, null)); // attendees hidden
    }

    [Fact] public void PresetsAreRecognisedAndSummarised()
    {
        var team = AccessPresets.Find("team")!;
        var row = new EventAccess { Areas = AccessPresets.ToJson(team.Areas) };
        Assert.Equal("team", AccessPresets.Of(row)?.Key);
        Assert.Equal("Edits tasks, event materials, files & notes · budget & revenue, pricing & orders hidden", AccessPresets.Summary(team.Areas));
        Assert.Null(AccessPresets.Of(new EventAccess { Areas = AccessPresets.ToJson(team.Areas), CanChangeStatus = true })); // custom
    }
}

// Event desk rules (desk.js), without a database
public class DeskTests
{
    [Theory]
    [InlineData("NE-ABC123-DEF456", "ABC123DEF456")]
    [InlineData("ne:abc 123 def 456", "ABC123DEF456")]
    [InlineData("ABC123DEF456", "ABC123DEF456")]
    public void BadgeCodesAreNormalised(string scanned, string code) => Assert.Equal(code, NordicEvents.Web.Services.DeskService.NormaliseCode(scanned));

    [Fact] public void ScanTimeIsTheDevicesUnlessItsClockIsWrong()
    {
        var now = new DateTime(2027, 1, 15, 9, 30, 0, DateTimeKind.Utc);
        Assert.Equal(now.AddMinutes(-29), NordicEvents.Web.Services.DeskService.ScanTime("2027-01-15T09:01:00Z", now));
        Assert.Equal(now, NordicEvents.Web.Services.DeskService.ScanTime("2027-01-15T10:00:00Z", now)); // in the future
        Assert.Equal(now, NordicEvents.Web.Services.DeskService.ScanTime("2027-01-10T09:00:00Z", now)); // days old
        Assert.Equal(now, NordicEvents.Web.Services.DeskService.ScanTime("nonsense", now));
    }

    [Fact] public void CancelledAndRecordingOnlyTicketsDontComeIn()
    {
        Assert.Equal("cancelled", NordicEvents.Web.Services.DeskService.Blocked(new Attendee { Payment = PaymentStatus.Cancelled })?.Outcome);
        Assert.Equal("recordings", NordicEvents.Web.Services.DeskService.Blocked(new Attendee { Payment = PaymentStatus.RecordingsOnly })?.Outcome);
        Assert.Equal("waitlist", NordicEvents.Web.Services.DeskService.Blocked(new Attendee { Status = RegistrationStatus.Waitlisted, Payment = PaymentStatus.Paid })?.Outcome);
        Assert.Null(NordicEvents.Web.Services.DeskService.Blocked(new Attendee { Status = RegistrationStatus.Registered, Payment = PaymentStatus.Pending }));
    }

    [Fact] public void WhoMayRunTheDesk()
    {
        var staff = new CurrentUser("s", "S", Role.Staff, null);
        var finance = new CurrentUser("f", "F", Role.Finance, null);
        var viewer = new CurrentUser("v", "V", Role.Viewer, null);
        Assert.Null(NordicEvents.Web.Services.DeskService.Refused(staff, Access.From(Role.Staff, null)));
        Assert.NotNull(NordicEvents.Web.Services.DeskService.Refused(finance, Access.From(Role.Finance, null)));
        Assert.NotNull(NordicEvents.Web.Services.DeskService.Refused(viewer, Access.From(Role.Viewer, null)));
        Assert.NotNull(NordicEvents.Web.Services.DeskService.Refused(staff, Access.From(Role.Staff, new EventAccess { Areas = "{\"attendees\":\"view\"}" })));
    }
}
