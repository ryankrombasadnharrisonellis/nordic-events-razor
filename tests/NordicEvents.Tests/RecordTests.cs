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
    private static EventRights Usual(Role r) => Access.From(r);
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

    [Fact] public void ViewersChangeNothing() =>
        Assert.All(Kinds.All.Values, k => Assert.Equal(Rule.None, RecordService.RuleFor(k, Board, Usual(Role.Viewer))));

    [Fact] public void AHiddenTabBlocksEvenOwnRows()
    {
        var hidden = new EventRights(false, Access.Areas.ToDictionary(a => a.Key, a => a.Key == "tasks" ? Level.Hidden : Level.View));
        Assert.False(RecordService.CanOpen(Kinds.Tasks, Tom, hidden, TaskOwnedBy("tom")));
        Assert.Equal(Rule.None, RecordService.RuleFor(Kinds.Tasks, Tom, hidden));
    }

    // The who-sees-what table and the record kinds must say the same thing: "Can change" in the table opens every
    // record on that tab; a role's extras in a kind's Perms (own rows, a few fields) only apply where the table says
    // "Can see", and the table names them in its note.
    [Fact] public void TheTableAndTheRecordRulesAgree()
    {
        foreach (var kind in Kinds.All.Values)
        {
            Assert.All(kind.Perms.Values, p => Assert.False(p.All, $"{kind.Key}: full change belongs in WhoSeesWhat, not Perms"));
            foreach (var role in WhoSeesWhat.Listed)
            {
                var cell = WhoSeesWhat.Tabs[role][kind.Area];
                if (cell.Level == Level.Edit)
                    Assert.Equal(Rule.All, RecordService.RuleFor(kind, new CurrentUser("x", "X", role, null), Usual(role)));
                if (kind.Perms.ContainsKey(role))
                {
                    Assert.Equal(Level.View, cell.Level);
                    Assert.False(string.IsNullOrEmpty(cell.Also), $"{role} on {kind.Area}: the table should say what they may still do");
                }
            }
        }
    }
}
