// Entities for the tables this app uses so far. Table and column names come from the shared schema
// (table = class name, column = camelCase property name; see AppDb). Times are UTC.
// Only the columns the ported screens need are mapped; the rest of each table is left alone.
using System.Text.Json.Serialization;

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
    public DateTime? ShipBy { get; set; } // materials leave the warehouse by this date
    public DateTime? ReturnBy { get; set; } // materials back in the warehouse by this date
    public DateTime? AgendaLockedAt { get; set; }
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
    // Planning settings (the calculator reads these; money incl. VAT unless named otherwise)
    public DateTime? DinnerDate { get; set; }
    public string? DinnerVenue { get; set; }
    public decimal? DinnerFoodTotal { get; set; }
    public decimal? DinnerDrinksTotal { get; set; }
    public int? DelegatePackagesContracted { get; set; }
    public int? DelegatePackagesOption { get; set; }
    public decimal? DelegatePackageRate { get; set; }
    public decimal? StaffPackageRate { get; set; }
    public int? StaffPackagesBooked { get; set; }
    public int? StandCapacity { get; set; }
    public decimal VatRate { get; set; } = 0.25m;
    public decimal TicketVatRate { get; set; } = 0.25m;
    public bool VatReclaimOn { get; set; }
    [JsonConverter(typeof(RawJson))] public string? FxRates { get; set; } // jsonb: { "EUR": 7.46 } = 1 unit → event currency
    public decimal? VenueQuoteMeetings { get; set; }
    public decimal? VenueQuoteRooms { get; set; }
    public decimal? StockDiscount { get; set; }
    public decimal? StockVatRate { get; set; }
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
    public List<Hotel> Hotels { get; set; } = [];
    public List<TravelLeg> TravelLegs { get; set; } = [];
    public List<EventKitItem> Kit { get; set; } = [];
    public List<Exhibitor> Exhibitors { get; set; } = [];
    public List<StockLine> StockLines { get; set; } = [];
    public List<BudgetLine> BudgetLines { get; set; } = [];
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
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public User? User { get; set; }
}

public class EventStaff
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string? UserId { get; set; }
    public string? SpeakerId { get; set; }
    public string Name { get; set; } = "";
    public PersonGroup Group { get; set; } = PersonGroup.Staff;
    public string? Team { get; set; }
    public string? BasedIn { get; set; }
    public string? EventRole { get; set; }
    public AttendanceStatus Status { get; set; } = AttendanceStatus.Invited;
    [JsonConverter(typeof(RawJson))] public string? Days { get; set; } // jsonb: { "2027-01-15": "YES" }
    public YesNoTbc Dinner { get; set; } = YesNoTbc.Tbc;
    public StayType? Stay { get; set; }
    public string? HotelId { get; set; }
    public int Rooms { get; set; } = 1; // 0 when sharing someone else's room
    [JsonConverter(typeof(RawJson))] public string? Nights { get; set; } // jsonb: { "2027-01-14": "YES" }
    public int ExtraNights { get; set; }
    public YesNoTbc HotelBooked { get; set; } = YesNoTbc.No;
    public TravelMode? TravelMode { get; set; }
    public YesNoTbc TravelBooked { get; set; } = YesNoTbc.No;
    public decimal? TravelCost { get; set; }
    public decimal? Fee { get; set; }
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
    public bool SlidesReceived { get; set; }
    public bool Recorded { get; set; }
    public List<SessionSpeaker> Speakers { get; set; } = [];
}

public class SessionSpeaker
{
    public string SessionId { get; set; } = "";
    public string SpeakerId { get; set; } = "";
    public string? Role { get; set; }
    public Speaker? Speaker { get; set; }
}

public class Speaker
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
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
    [JsonConverter(typeof(RawJson))] public string? Days { get; set; } // jsonb: { "2027-01-15": "NO" } - days not listed count as YES
    public string? BadgeCode { get; set; } // made by the database
    public string? Phone { get; set; }
    public bool MarketingConsent { get; set; }
    public string? VmsMatchStatus { get; set; }
    public string? Notes { get; set; }
    public string? BadgeName { get; set; }
    public string? SalesRepId { get; set; }
    public bool FromVms { get; set; } // order details come from VMS and are changed there
    public DateTime? OrderDate { get; set; }
    public string? PaymentNote { get; set; }
    public List<string> PreviousEventIds { get; set; } = [];
    public DateTime? WelcomeEmailSentAt { get; set; }
    public string? WelcomeEmailSentBy { get; set; }
    public YesNoTbc JoiningInfoSent { get; set; } = YesNoTbc.No;
    public YesNoTbc BadgePrinted { get; set; } = YesNoTbc.No;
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
    public BudgetCategory Category { get; set; } = BudgetCategory.Other;
    public string Description { get; set; } = "";
    public decimal Planned { get; set; } // total incl. VAT
    public decimal? Actual { get; set; }
    public decimal? Qty { get; set; }
    public decimal? UnitPrice { get; set; }
    public decimal? VatRate { get; set; } // blank = the event's VAT rate
    public decimal? VatDeductible { get; set; }
    public decimal? PaidToDate { get; set; }
    public SpendStatus Status { get; set; } = SpendStatus.Estimate;
    public string? SupplierId { get; set; }
    public string? Notes { get; set; }
    public string Currency { get; set; } = "GBP";
    public string? InvoiceRef { get; set; }
    public string? PoNumber { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime? PaidAt { get; set; }
    public Supplier? Supplier { get; set; }
}

public class Supplier
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
}

public class Hotel
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal? PackagePrice { get; set; } // incl. VAT
    public int? PackageNights { get; set; }
    public bool IsFree { get; set; }
}

public class TravelLeg
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string PersonId { get; set; } = "";
    public TravelMode Type { get; set; } = Data.TravelMode.Flight;
    public string FromLocation { get; set; } = "";
    public string ToLocation { get; set; } = "";
    public DateTime? DepartAt { get; set; }
    public DateTime? ArriveAt { get; set; }
    public string? Carrier { get; set; }
    public string? ServiceNo { get; set; }
    public BookingStatus Status { get; set; } = BookingStatus.ToBook;
    public decimal? Cost { get; set; }
}

public class EventKitItem
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string? CatalogueItemId { get; set; } // empty for a free-text line
    public string? ItemName { get; set; }
    public string? Group { get; set; }
    public int Quantity { get; set; } = 1;
    public KitStatus Status { get; set; } = KitStatus.Requested;
    public int? QtyHave { get; set; }
    public string? CurrentlyAt { get; set; } // EVENT_OFFICE | UK | OTHER
    public decimal? Cost { get; set; }
}

public class Exhibitor
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string StandNumber { get; set; } = "";
    public string? Company { get; set; }
    public decimal? FeeExclVat { get; set; }
    public bool IsOwnStand { get; set; }
}

public class StockLine
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string ProductId { get; set; } = "";
    public StockSource Source { get; set; } = StockSource.Warehouse;
    public int FromPreviousEvent { get; set; }
    public int ShipFromWarehouse { get; set; }
    public int? DirectQty { get; set; }
    public Product? Product { get; set; }
}

public class Product
{
    public string Id { get; set; } = Ids.New();
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal ListPrice { get; set; }
    public string Currency { get; set; } = "GBP";
}

public class Asset
{
    public string Id { get; set; } = Ids.New();
    public AssetStatus Status { get; set; }
}

// The steps that become tasks for a new event (Checklists page in the Node app)
public class ChecklistTemplate
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public EventType? EventType { get; set; }
    public List<ChecklistTemplateItem> Items { get; set; } = [];
}

public class ChecklistTemplateItem
{
    public string Id { get; set; } = Ids.New();
    public string TemplateId { get; set; } = "";
    public string Title { get; set; } = "";
    public EventPhase Phase { get; set; }
    public string? Category { get; set; }
    public int DaysFromStart { get; set; } // negative = before the event starts, positive = after it ends
    public Priority Priority { get; set; } = Priority.Medium;
    public int SortOrder { get; set; }
}
