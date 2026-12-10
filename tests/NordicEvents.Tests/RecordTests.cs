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

    [Fact] public void AnOpenTaskLetsItsOwnerEditTheTabItWorksOn()
    {
        var hotelKind = Kinds.All.Values.First(k => k.Path == "hotels");
        // Usual staff rights: only their own hotel row - until they own a Hotel task
        Assert.NotEqual(Rule.All, RecordService.RuleFor(hotelKind, Tom, Usual(Role.Staff)));
        var withTask = Access.From(Role.Staff, null, taskAreas: ["Hotel", "Comms", null]);
        Assert.Equal(Rule.All, RecordService.RuleFor(hotelKind, Tom, withTask));
        Assert.Equal(["staff"], withTask.FromTasks);
        // A custom grant with Staff hidden: the task still opens it
        var hidden = Access.From(Role.Staff, new EventAccess { Areas = "{\"staff\":\"hidden\",\"budget\":\"hidden\"}" }, taskAreas: ["Hotel", "Budget"]);
        Assert.True(hidden.Edits("staff"));
        Assert.True(RecordService.MayDelete(hotelKind, Tom, hidden, new Hotel()));
        // ...but a task never reveals hidden money
        Assert.False(hidden.Sees("budget"));
        Assert.False(hidden.Money);
        Assert.Equal(Rule.None, RecordService.RuleFor(Kinds.BudgetLines, Tom, hidden));
        // Viewers get nothing from tasks
        Assert.Empty(Access.From(Role.Viewer, null, taskAreas: ["Hotel"]).FromTasks);
        // Areas with no tab of their own unlock nothing; Venue has its own tab since 10 Dec
        Assert.Null(Access.TaskTab("Comms"));
        Assert.Equal("venue", Access.TaskTab("Venue"));
        Assert.Equal("food", Access.TaskTab(" catering "));
    }

    [Fact] public void SetUpsSavedBeforeTheVenueTabGiveItTheStaffLevel()
    {
        Assert.Equal(Level.Hidden, Access.CleanAreas("{\"staff\":\"hidden\"}")["venue"]);
        Assert.Equal(Level.Edit, Access.CleanAreas("{\"staff\":\"edit\"}")["venue"]);
        Assert.Equal(Level.View, Access.CleanAreas("{\"staff\":\"edit\",\"venue\":\"view\"}")["venue"]);
        // So a "Tasks only" or "Logistics" set-up saved without Venue is still recognised
        foreach (var key in new[] { "tasks", "logistics", "team" })
        {
            var before = AccessPresets.Find(key)!.Areas.Where(a => a.Key != "venue").ToDictionary(a => a.Key, a => a.Value.ToString().ToLowerInvariant());
            Assert.Equal(key, AccessPresets.Of(new EventAccess { Areas = System.Text.Json.JsonSerializer.Serialize(before) })?.Key);
        }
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
