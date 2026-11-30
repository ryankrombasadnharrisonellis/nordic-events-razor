// Entities for the tables this app uses so far. Table and column names come from the shared schema
// (table = class name, column = camelCase property name; see AppDb). Times are UTC.
// Only the columns the ported screens need are mapped; the rest of each table is left alone.
namespace NordicEvents.Web.Data;

public class User
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public Role Role { get; set; } = Role.Staff;
    public string? JobTitle { get; set; }
    public string? HomeCity { get; set; }
    public string? AvatarColor { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class Brand
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string ShortCode { get; set; } = "";
    public string? Colour { get; set; }
}

public class Venue
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public string City { get; set; } = "";
    public string Country { get; set; } = "";
    public string? Postcode { get; set; }
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    public int? Capacity { get; set; }
    public string? ContactName { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    public string? WifiInfo { get; set; }
    public string? LoadingInfo { get; set; }
    public string? Notes { get; set; }
}

public class Event
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public EventType Type { get; set; } = EventType.Conference;
    public EventStatus Status { get; set; } = EventStatus.Planning;
    public string? Description { get; set; }
    public string? Objectives { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public DateTime? SetupDate { get; set; }
    public string Timezone { get; set; } = "Europe/London";
    public string? City { get; set; }
    public string? Country { get; set; }
    public bool IsVirtual { get; set; }
    public int? ExpectedAttendees { get; set; }
    public decimal? TargetRevenue { get; set; }
    public decimal? BudgetTotal { get; set; }
    public string Currency { get; set; } = "GBP";
    public string? CoverColour { get; set; }
    public string? VenueRooms { get; set; }
    public int? RoomCapacity { get; set; }
    public string? HotelCheckInTime { get; set; }
    public string? HotelCheckOutTime { get; set; }
    public string? OwnerId { get; set; }
    public string? VenueId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public User? Owner { get; set; }
    public Venue? Venue { get; set; }
    public List<EventBrand> Brands { get; set; } = [];
    public List<EventTask> Tasks { get; set; } = [];
    public List<Attendee> Attendees { get; set; } = [];
    public List<Session> Sessions { get; set; } = [];
    public List<EventStaff> Staff { get; set; } = [];
}

public class EventBrand
{
    public string EventId { get; set; } = "";
    public string BrandId { get; set; } = "";
    public bool IsLead { get; set; }
    public Brand Brand { get; set; } = null!;
}

// The "Task" table (TaskStatus etc. would clash with System.Threading.Tasks.Task as a class name)
public class EventTask
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public EventPhase Phase { get; set; } = EventPhase.PreEvent;
    public string? Category { get; set; }
    public TaskStatus Status { get; set; } = TaskStatus.Todo;
    public Priority Priority { get; set; } = Priority.Medium;
    public DateTime? DueDate { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Event Event { get; set; } = null!;
    public List<TaskOwner> Owners { get; set; } = [];
}

public class TaskOwner
{
    public string TaskId { get; set; } = "";
    public string UserId { get; set; } = "";
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    public User User { get; set; } = null!;
}

public class EventAccess
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Areas { get; set; } = "{}"; // jsonb: { "tasks": "edit" | "view" | "hidden", ... }
    public bool CanEditEvent { get; set; }
    public bool CanChangeStatus { get; set; }
    public bool CanManageAccess { get; set; }
}

public class EventStaff
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string? UserId { get; set; }
    public string? SpeakerId { get; set; }
    public string Name { get; set; } = "";
    public PersonGroup Group { get; set; } = PersonGroup.Staff;
    public string? EventRole { get; set; }
    public AttendanceStatus Status { get; set; } = AttendanceStatus.Invited;
}

public class Session
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string Title { get; set; } = "";
    public SessionType Type { get; set; } = SessionType.Talk;
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string? Room { get; set; }
    public double? CpdPoints { get; set; }
    public string? TimeLabel { get; set; }
}

public class Attendee
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Email { get; set; }
    public string? Organisation { get; set; }
    public string? PractitionerType { get; set; }
    public string? Country { get; set; }
    public string? TicketType { get; set; }
    public RegistrationStatus Status { get; set; } = RegistrationStatus.Registered;
    public DateTime? CheckedInAt { get; set; }
    public string? CheckedInBy { get; set; }
    public bool IsWalkIn { get; set; }
    public string? Dietary { get; set; }
    public string? OrderNo { get; set; }
    public PaymentStatus Payment { get; set; } = PaymentStatus.Pending;
    public string? Currency { get; set; }
    public decimal? Total { get; set; }
    public string? BadgeCode { get; set; } // made by the database
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Activity
{
    public string Id { get; set; } = Ids.New();
    public string? EventId { get; set; }
    public string? UserId { get; set; }
    public string Action { get; set; } = "";
    public string Entity { get; set; } = "";
    public string? EntityId { get; set; }
    public string Summary { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public User? User { get; set; }
    public Event? Event { get; set; }
}

public class BudgetLine
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public decimal Planned { get; set; }
    public decimal? Actual { get; set; }
}

public class Asset
{
    public string Id { get; set; } = Ids.New();
    public AssetStatus Status { get; set; }
}
