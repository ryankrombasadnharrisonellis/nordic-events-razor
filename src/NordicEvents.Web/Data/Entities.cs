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
    public string? Department { get; set; }
    public string? Phone { get; set; }
    public string? Notes { get; set; }
    public string? PhotoUrl { get; set; }
    public string? Dietary { get; set; }
    public string? HomeCountry { get; set; }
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
    public string? Description { get; set; }
    public string? LogoUrl { get; set; }
    public string? Website { get; set; }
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
    public string? Website { get; set; }
    public int? Rating { get; set; } // 1-5, how well it worked for us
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
    // An event can be created before its dates are decided. The shared schema needs a start and end, so an
    // undated event is stored on this day (it sorts after every dated event) and shows "Dates to be decided".
    public static readonly DateTime DatesTbcDay = new(2999, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    public bool DatesTbc => IsTbcDay(StartDate);
    public static bool IsTbcDay(DateTime d) => d.Year >= DatesTbcDay.Year; // in any time zone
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
    public string? VenueBookingRef { get; set; }
    public string? VenueBookedBy { get; set; } // the Nordic company the venue invoices
    public DateTime? FxRatesAsOf { get; set; }
    public string? FxRatesSource { get; set; }
    public string? VmsProductId { get; set; } // the event's ticket product in VMS: delegates come from its orders
    public string? DeliveryAddress { get; set; }
    public string? DeliveryContact { get; set; }
    public string? DeliveryInstructions { get; set; }
    public string? Courier { get; set; }
    public string? PackedBy { get; set; }
    public DateTime? StockCountDate { get; set; }
    public string? StockPreviousEvent { get; set; } // stock coming back from this event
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
    public List<CateringOrder> Catering { get; set; } = [];
    public List<Comment> Comments { get; set; } = [];
    public List<Document> Documents { get; set; } = [];
    public List<EventOffer> Offers { get; set; } = [];
    public List<EventOrder> Orders { get; set; } = [];
    public List<Lead> Leads { get; set; } = [];
    public List<Review> Reviews { get; set; } = [];
    public EventReport? Report { get; set; }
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
    public string? BadgeTitle { get; set; }
    public string? Dietary { get; set; }
    public string? RoomType { get; set; }
    public string? SharingWithId { get; set; }
    public string? HotelBookingRef { get; set; }
    public string? Arrival { get; set; }
    public string? Departure { get; set; }
    public bool ContractSigned { get; set; }
    public bool BioReceived { get; set; }
    public string? AvNeeds { get; set; }
    public string? ShiftNotes { get; set; }
    public string? Notes { get; set; }
    public Speaker? Speaker { get; set; }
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
    public string? Description { get; set; }
    public string? Track { get; set; }
    public int? Capacity { get; set; }
    public bool IsPublic { get; set; } = true;
    public string? Notes { get; set; }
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
    public string? Title { get; set; }
    public string? Organisation { get; set; }
    public string? Country { get; set; }
    public decimal? DefaultFee { get; set; }
    public string? FeeCurrency { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Bio { get; set; }
    public string? Topics { get; set; }
    public string? Linkedin { get; set; }
    public string? PhotoUrl { get; set; }
    public bool IsInternal { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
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
    public string? ContactName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Country { get; set; }
    public string? Website { get; set; }
    public string? City { get; set; }
    public string? Services { get; set; } // what we use them for
    public bool Preferred { get; set; }
    public int? Rating { get; set; } // 1-5, how well they worked for us
    public string? Notes { get; set; }
}

public class Hotel
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal? PackagePrice { get; set; } // incl. VAT
    public int? PackageNights { get; set; }
    public bool IsFree { get; set; }
    public string? Address { get; set; }
    public string? Role { get; set; }
    public string? BookingRef { get; set; }
    public string? Contact { get; set; }
    public string? Notes { get; set; }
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
    public string? BookingRef { get; set; }
    public string? Notes { get; set; }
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
    public string? DayBox { get; set; } // "pre" = before the event, "1", "2"… = that day's box, empty = whole event
    public string? Timing { get; set; }
    public int? QuantityReturned { get; set; }
    public int? QuantityLeftover { get; set; }
    public int? QuantityDamaged { get; set; }
    public int? QuantityMissing { get; set; }
    public string? BoxLabel { get; set; }
    public int SortOrder { get; set; }
    public string? Notes { get; set; }
    public string? PreviousQty { get; set; }
    public string? PackingZone { get; set; }
    public string? OwnerId { get; set; }
    public CatalogueItem? CatalogueItem { get; set; }
}

public class Exhibitor
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string StandNumber { get; set; } = "";
    public string? Company { get; set; }
    public decimal? FeeExclVat { get; set; }
    public bool IsOwnStand { get; set; }
    public string? ContactPerson { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public YesNoTbc Invoiced { get; set; } = YesNoTbc.No;
    public YesNoTbc Paid { get; set; } = YesNoTbc.No;
    public string? Notes { get; set; }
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
    public string? Bin { get; set; }
    public int? InBin { get; set; }
    public bool ToConfirm { get; set; }
    public string? Note { get; set; }
    public Product? Product { get; set; }
}

public class Product
{
    public string Id { get; set; } = Ids.New();
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal ListPrice { get; set; }
    public string Currency { get; set; } = "GBP";
    public string? Category { get; set; }
    public string? Manufacturer { get; set; }
    public string? Size { get; set; }
    public string? BrandId { get; set; }
    public Brand? Brand { get; set; }
    public bool Active { get; set; } = true;
}

public class PriceList
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Currency { get; set; } = "GBP";
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
}

public class PriceListItem
{
    public string Id { get; set; } = "";
    public string PriceListId { get; set; } = "";
    public string ProductId { get; set; } = "";
    public decimal Price { get; set; }
}

public class Asset
{
    public string Id { get; set; } = Ids.New();
    public string AssetTag { get; set; } = ""; // printed on the QR / barcode label
    public string CatalogueItemId { get; set; } = "";
    public AssetStatus Status { get; set; } = AssetStatus.InStorage;
    public string LocationName { get; set; } = ""; // "Copenhagen HQ store", "ExCeL London", "In transit - DHL"
    public string? City { get; set; }
    public string? Country { get; set; }
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    public string? EventId { get; set; }
    public string? Contents { get; set; }
    public string? Condition { get; set; }
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public string? Notes { get; set; }
    public CatalogueItem? CatalogueItem { get; set; }
    public Event? Event { get; set; }
    public List<AssetMovement> Movements { get; set; } = [];
    public List<BoxItem> Items { get; set; } = [];
}

// What is packed in a tagged box right now (own schema box_contents): the items go wherever the box goes
public class BoxItem
{
    public string Id { get; set; } = Ids.New();
    public string AssetId { get; set; } = "";
    public string CatalogueItemId { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public DateTime PackedAt { get; set; } = DateTime.UtcNow;
    public string? PackedById { get; set; }
    public Asset? Asset { get; set; }
    public CatalogueItem? CatalogueItem { get; set; }
}

public class CatalogueItem
{
    public string Id { get; set; } = Ids.New();
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public CatalogueCategory Category { get; set; } = CatalogueCategory.Other;
    public string? Description { get; set; }
    public string? BrandId { get; set; }
    public string? Dimensions { get; set; }
    public double? WeightKg { get; set; }
    public decimal? UnitCost { get; set; }
    public string Currency { get; set; } = "GBP";
    public MaterialKind Kind { get; set; } = MaterialKind.Stock;
    public int StockOnHand { get; set; }
    public int? ReorderLevel { get; set; }
    public int? LeadTimeDays { get; set; }
    public string? SupplierName { get; set; }
    public bool IsReusable { get; set; } = true;
    public bool Active { get; set; } = true;
    public string? Section { get; set; } // e.g. "Genetic tests", "Patient test handouts"
    public string? Format { get; set; } // e.g. "Roll-up", "A4 brochure"
    public string? StoredAt { get; set; } // where the stock lives, e.g. "UK office"
    public string? ImageUrl { get; set; }
    public string? Image2Url { get; set; } // second side / page
    public string? DesignFileUrl { get; set; }
    public string? Language { get; set; }
    public string? Region { get; set; } // market the artwork is for
    public string? Version { get; set; } // artwork date, YYYY-MM
    public string? CatalogueStatus { get; set; } // design team's status, e.g. "In use", "Count needed"
    public string? SourceFile { get; set; }
    public string? DesignId { get; set; } // identical designs share one id
    public string? Edition { get; set; }
    public int? Pages { get; set; }
    public int? UsualQty { get; set; }
    public string? BrandLabel { get; set; }
    public string? Notes { get; set; }
    public string? MadeForEventId { get; set; }
    public Brand? Brand { get; set; }
    public Event? MadeForEvent { get; set; }
}

public class Shipment
{
    public string Id { get; set; } = Ids.New();
    public string Number { get; set; } = ""; // waybill number, e.g. NE26-0007
    public ShipmentStatus Status { get; set; } = ShipmentStatus.Draft;
    public string? EventId { get; set; }
    // Sender (where the courier collects)
    public string FromName { get; set; } = "";
    public string? FromCompany { get; set; }
    public string? FromAddress { get; set; }
    public string? FromPostcode { get; set; }
    public string? FromCity { get; set; }
    public string? FromCountry { get; set; }
    public string? FromContact { get; set; }
    public string? FromPhone { get; set; }
    public string? FromEmail { get; set; }
    // Receiver
    public string ToName { get; set; } = "";
    public string? ToCompany { get; set; }
    public string? ToAddress { get; set; }
    public string? ToPostcode { get; set; }
    public string? ToCity { get; set; }
    public string? ToCountry { get; set; }
    public string? ToContact { get; set; }
    public string? ToPhone { get; set; }
    public string? ToEmail { get; set; }
    public double? ToLat { get; set; }
    public double? ToLng { get; set; }
    // Service
    public string? Carrier { get; set; }
    public string? Service { get; set; }
    public DateTime? CollectionDate { get; set; }
    public DateTime? DeliverBy { get; set; }
    public string? Instructions { get; set; }
    public string? Reference { get; set; }
    public string? TrackingNumber { get; set; }
    public decimal? Cost { get; set; }
    public string Currency { get; set; } = "GBP";
    // Customs (when the boxes cross a customs border, e.g. UK ↔ EU)
    public bool Customs { get; set; }
    public string? CustomsReason { get; set; }
    public string? CustomsDescription { get; set; }
    public decimal? CustomsValue { get; set; }
    public DateTime? WaybillAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public string? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Event? Event { get; set; }
    public User? CreatedBy { get; set; }
    public List<AssetMovement> Parcels { get; set; } = [];
}

public class AssetMovement
{
    public string Id { get; set; } = Ids.New();
    public string AssetId { get; set; } = "";
    public string? EventId { get; set; }
    public string FromLocation { get; set; } = "";
    public string ToLocation { get; set; } = "";
    public string? Carrier { get; set; }
    public string? TrackingNumber { get; set; }
    public DateTime? ShipDate { get; set; }
    public DateTime? EtaDate { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public MovementStatus Status { get; set; } = MovementStatus.Planned;
    public decimal? Cost { get; set; }
    public string Currency { get; set; } = "GBP";
    public string? Notes { get; set; }
    public string? ShipmentId { get; set; }
    [JsonConverter(typeof(RawJson))] public string? Destination { get; set; } // jsonb: location name, city, country and coordinates at dispatch
    public string? Contents { get; set; } // what is packed in this box for this trip
    public double? WeightKg { get; set; }
    public string? Dimensions { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Asset? Asset { get; set; }
    public Event? Event { get; set; }
    public Shipment? Shipment { get; set; }
}

// A named list of catalogue items to print and tick off ("Roadshow van - everything"); it books no stock
public class CatalogueList
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string? Notes { get; set; }
    public string? EventId { get; set; }
    public string? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Event? Event { get; set; }
    public User? CreatedBy { get; set; }
    public List<CatalogueListItem> Items { get; set; } = [];
}

public class CatalogueListItem
{
    public string Id { get; set; } = Ids.New();
    public string ListId { get; set; } = "";
    public string CatalogueItemId { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public string? Note { get; set; }
    public bool Checked { get; set; }
    public int SortOrder { get; set; }
    public CatalogueItem? CatalogueItem { get; set; }
}

public class CateringOrder
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public DateTime Date { get; set; }
    public MealType MealType { get; set; } = MealType.Lunch;
    public string? SupplierId { get; set; }
    public int Headcount { get; set; }
    public string? DietaryNotes { get; set; }
    public decimal? CostPerHead { get; set; }
    public decimal? TotalCost { get; set; }
    public string Currency { get; set; } = "GBP";
    public BookingStatus Status { get; set; } = BookingStatus.ToBook;
    public string? Notes { get; set; }
    public Supplier? Supplier { get; set; }
}

public class Comment
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public User? User { get; set; }
}

public class Document
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class DocumentFile
{
    public string DocumentId { get; set; } = "";
    public string FileName { get; set; } = "";
    public byte[] Data { get; set; } = [];
}

public class EventOffer
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string ProductId { get; set; } = "";
    public decimal EventPrice { get; set; }
    public string? PromoCode { get; set; }
    public DateTime? ValidUntil { get; set; }
    public string? Notes { get; set; }
    public Product? Product { get; set; }
}

public class EventOrder
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string? AttendeeId { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Draft;
    public decimal Total { get; set; }
    public string Currency { get; set; } = "GBP";
    [JsonConverter(typeof(RawJson))] public string? Lines { get; set; } // jsonb: [{ sku, name, qty, price }]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Attendee? Attendee { get; set; }
}

public class Lead
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string? AttendeeId { get; set; }
    public string Name { get; set; } = "";
    public string? Organisation { get; set; }
    public string? Email { get; set; }
    public string? Interest { get; set; }
    public int? Rating { get; set; }
    public LeadStatus Status { get; set; } = LeadStatus.New;
    public string? OwnerName { get; set; }
    public DateTime? FollowUpDue { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Review
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string? SupplierId { get; set; }
    public string? VenueId { get; set; }
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public string? UserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Supplier? Supplier { get; set; }
    public Venue? Venue { get; set; }
    public User? User { get; set; }
}

public class EventReport
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public int? AttendeesActual { get; set; }
    public int? LeadsCaptured { get; set; }
    public int? OrdersCount { get; set; }
    public decimal? Revenue { get; set; }
    public decimal? TotalCost { get; set; }
    public string? WhatWentWell { get; set; }
    public string? WhatToImprove { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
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

public class StockMovement
{
    public string Id { get; set; } = Ids.New();
    public string CatalogueItemId { get; set; } = "";
    public string? EventId { get; set; }
    public StockMovementType Type { get; set; }
    public int Quantity { get; set; }
    public string? Note { get; set; }
    public string? UserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Event? Event { get; set; }
    public User? User { get; set; }
}

// A request to the design team (Design requests board in the Node app): made when a design item goes on an event's list
public class DesignJob
{
    public string Id { get; set; } = Ids.New();
    public string Title { get; set; } = "";
    public string Type { get; set; } = "";
    public DesignJobStatus Status { get; set; } = DesignJobStatus.New;
    public string? EventId { get; set; }
    public string? CatalogueItemId { get; set; }
    public string? Markets { get; set; }
    public int? Copies { get; set; }
    public DateTime? NeededBy { get; set; }
    public string? Notes { get; set; }
    public string? AssignedTo { get; set; } // designer's name
    public string? RequestedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Event? Event { get; set; }
    public CatalogueItem? CatalogueItem { get; set; }
    public User? RequestedBy { get; set; }
    public List<DesignAttachment> Attachments { get; set; } = [];
}

// A picture on a design request, kept in the database
public class DesignAttachment
{
    public string Id { get; set; } = Ids.New();
    public string JobId { get; set; } = "";
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public int Size { get; set; }
    public byte[] Data { get; set; } = [];
    public string? UploadedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// The delegate guide or staff handbook of one event (own schema, see db/2026-12-02-event-guides.sql).
// Content holds only the hand-written parts; dates, venue, programme, speakers, hotels and team come live from the event.
public class EventGuide
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string Kind { get; set; } = "DELEGATE"; // DELEGATE | STAFF
    public string Token { get; set; } = "";
    public bool Enabled { get; set; }
    public string Content { get; set; } = "{}"; // jsonb
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedById { get; set; }
}

// How to get to one venue, for the guides of every event held there (own schema, see db/2026-12-02-event-guides.sql).
// No foreign key: a demo reset recreates venues; rows for venues that no longer exist are never read.
public class VenueGuide
{
    public string VenueId { get; set; } = "";
    public string Content { get; set; } = "{}"; // jsonb, Services/Guides/VenueTravel
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedById { get; set; }
}

// A printable offer sheet for one event (own schema, see db/2026-12-02-offer-sheets.sql). Kind = PRODUCTS | PACKAGES | GENETIC | SUPPLEMENTS.
public class OfferSheet
{
    public string Id { get; set; } = Ids.New();
    public string EventId { get; set; } = "";
    public string Kind { get; set; } = "PACKAGES";
    public string Title { get; set; } = "";
    public string Content { get; set; } = "{}"; // jsonb
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedById { get; set; }
}
