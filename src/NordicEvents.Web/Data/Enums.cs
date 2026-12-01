// The database's own enum types (made by the Node app's Prisma schema: "EventStatus" with values like
// "POST_EVENT"). C# members are PascalCase; UpperSnakeNameTranslator maps PostEvent ↔ POST_EVENT.
namespace NordicEvents.Web.Data;

public enum Role { Admin, EventManager, Staff, Finance, Viewer }
public enum EventType { Conference, Exhibition, TradeShow, Workshop, Masterclass, Training, Webinar, ClinicDay, Social, Internal }
public enum EventStatus { Idea, Planning, Confirmed, Live, PostEvent, Closed, Cancelled }
public enum EventPhase { PreEvent, OnSite, PostEvent }
public enum TaskStatus { Todo, InProgress, Blocked, Done }
public enum Priority { Low, Medium, High, Urgent }
public enum AssetStatus { InStorage, Reserved, InTransit, AtEvent, Returning, InRepair, Lost, Retired }
public enum PersonGroup { Staff, Speaker, Vip, Guest, SalesRep, Clinical, Videographer }
public enum AttendanceStatus { Invited, Confirmed, Tentative, Declined, Attended }
public enum PaymentStatus { Paid, Pending, Foc, Cancelled, RecordingsOnly }
public enum RegistrationStatus { Invited, Registered, Waitlisted, CheckedIn, NoShow, Cancelled }
public enum YesNoTbc { Yes, No, Tbc }
public enum SessionType { Keynote, Talk, Panel, Workshop, Demo, Break, Meal, Networking, Registration, Setup, Breakdown }
public enum StayType { Hotel, GroupHouse, Apartment, OwnHome, SelfBooked, Tbc }
public enum TravelMode { Flight, Train, Car, Local, Tbc }
public enum BookingStatus { ToBook, Requested, Booked, Confirmed, Cancelled }
public enum BudgetCategory { Venue, StandSpace, Travel, Accommodation, Catering, PrintAndDesign, Shipping, AvAndTech, Speakers, Marketing, Giveaways, StaffCosts, Insurance, Contingency, Other }
public enum SpendStatus { Estimate, Quoted, Approved, Ordered, Invoiced, Paid, InHouse }
public enum KitStatus { ToOrder, NotNeeded, Requested, Reserved, Packed, Shipped, AtVenue, Returning, Returned, Consumed, Missing }
public enum StockSource { Warehouse, Direct }
public enum MealType { Breakfast, CoffeeBreak, Lunch, Dinner, DrinksReception, StaffMeal, Snacks }
public enum OrderStatus { Draft, PaymentLinkSent, Paid, SyncedToVms, FailedSync, Cancelled, Refunded }
public enum LeadStatus { New, Contacted, MeetingBooked, FirstOrder, NotInterested }
public enum ShipmentStatus { Draft, Ready, InTransit, Delivered }
public enum MaterialKind { Stock, Consumable, Print, Design, Digital }
public enum StockMovementType { Dispatch, Return, Leftover, Damaged, Missing, Moved, Adjust }
public enum CatalogueCategory { Poster, BacklitBanner, ClinicalHandout, OfferForm, DigitalAsset, EventMaterial, ShippingBox, FlightCase, Banner, RollUp, Backdrop, TableCloth, PrintedMaterial, Brochure, PriceList, TestKit, Sample, Merchandise, Display, AvEquipment, Furniture, Stationery, Other }
public enum DesignJobStatus { New, InDesign, InReview, MakingEdits, Done, NotNow }
public enum MovementStatus { Planned, Booked, InTransit, Delivered, Delayed, CustomsHold, Lost }
