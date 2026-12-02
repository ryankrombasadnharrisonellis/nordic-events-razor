using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Records;

// Kinds for the other event tabs: Staff & travel (people, hotel stays, hotels, travel bookings), Agenda (sessions),
// Food (catering), Event materials (materials list, stock for sale), Pricing & orders (offers, stands) and
// Post-event (leads, feedback). Same fields, rules and wording as the Node app.
public static partial class Kinds
{
    private static partial IEnumerable<RecordKind> More() =>
        [Staff, HotelStay, Hotels, TravelLegs, Catering, Sessions, Kit, StockLines, Offers, Exhibitors, Leads, Feedback];

    public static readonly string[] StaffRoles = ["Event lead", "Stand staff", "Sales", "Speaker host", "Registration desk", "Logistics", "Clinical educator"];
    public static readonly string[] Teams = ["Management", "Admin", "Clinical", "Marketing", "PR", "Sales Team", "Bus Dev DACH", "Tech", "Speaker", "Videographer", "Guest"];
    public static readonly string[] RoomTypes = ["Double - single occupancy", "Double - double occupancy", "Twin", "Apartment", "Suite"];
    public static readonly string[] HotelRoles = ["Speaker hotel", "Team hotel", "Group house", "Apartment"];
    public static readonly string[] Zones = ["Registration desk", "Smoothie table", "Test kits table", "Nordic supplements tables", "Other supplements tables", "Seat drop", "Stage / Ballroom 1+2", "Exhibition - foyer", "General"];
    public static readonly string[] Sections = ["Misc", "Furniture & display", "Registration desk", "Seat drops", "Day 1 handouts", "Day 2 handouts", "Day 3 handouts", "Table folders", "Loose brochures for tables", "Posters", "Sample reports", "Offers & flyers", "Test kits", "Banners", "Supplements for sale", "Speaker gifts", "Other"];
    public static Opt[] Locations(string? city) => [new("EVENT_OFFICE", $"{(string.IsNullOrEmpty(city) ? "Event city" : city)} office"), new("UK", "UK office"), new("OTHER", "Other")];
    public static readonly Dictionary<string, string> GroupLabels = new()
    {
        ["STAFF"] = "Team", ["SPEAKER"] = "Speaker", ["VIP"] = "VIP", ["GUEST"] = "Guest", ["SALES_REP"] = "Sales rep", ["CLINICAL"] = "Clinical", ["VIDEOGRAPHER"] = "Videographer",
    };
    public static string GroupLabel(PersonGroup g) => GroupLabels.GetValueOrDefault(Fmt.Code(g), Fmt.Label(g));
    public static readonly Dictionary<string, string> StayLabels = new()
    {
        ["HOTEL"] = "Hotel", ["GROUP_HOUSE"] = "Group house", ["APARTMENT"] = "Apartment", ["OWN_HOME"] = "Own home", ["SELF_BOOKED"] = "Self-booked", ["TBC"] = "TBC",
    };
    public static string StayLabel(StayType? s) => s is null ? "TBC" : StayLabels[Fmt.Code(s.Value)];
    public static readonly string[] Away = ["HOTEL", "APARTMENT", "GROUP_HOUSE"];
    public static bool IsAway(StayType? s) => s is StayType.Hotel or StayType.Apartment or StayType.GroupHouse;
    private static Field Ynt(string name, string label, ShowIf? show = null) =>
        new() { Name = name, Label = label, Type = FieldType.Enum, EnumType = typeof(YesNoTbc), Options = Field.YesNoTbc, NoEmpty = true, Show = show };
    private static string DayJson(IEnumerable<string> keys, string v) => System.Text.Json.JsonSerializer.Serialize(keys.ToDictionary(k => k, _ => v));

    // ── People at the event: team, speakers, VIPs, guests, sales reps ──
    private static readonly Perm OwnRow = new(Own: (row, me) => ((EventStaff)row).UserId == me.Id);

    private static List<Field> StaffFields(RecordCtx c)
    {
        var p = c.Row as EventStaff;
        var e = c.Event;
        var onEvent = e.Staff;
        var hotelCard = e.Hotels.Select(h => new Opt(h.Id, h.Name + (h.Role is null ? "" : $" · {h.Role}"))).ToArray();
        var awayShow = new ShowIf("stay", Away);
        var travelShow = new ShowIf("travelMode", ["", "LOCAL"], Not: true);
        var speakerShow = new ShowIf("group", ["SPEAKER"]);
        return
        [
            Field.H("Person"),
            new() { Name = "personType", Label = "Who", Type = FieldType.Ref, Local = true, CreateOnly = true, Wide = true, NoEmpty = true,
                Options = [new("user", "Someone on the team (has a login)"), new("speaker", "A speaker from the directory"), new("newSpeaker", "A new speaker (adds them to the directory)"), new("name", "Someone else (VIP, guest, freelancer…)")] },
            new() { Name = "userId", Label = "Team member", Type = FieldType.Ref, Required = true, CreateOnly = true, Wide = true, Show = new("personType", ["user"]),
                Options = c.Lookups.Users.Where(u => onEvent.All(x => x.UserId != u.Id))
                    .Select(u => new Opt(u.Id, $"{u.Name}{(u.JobTitle is null ? "" : $" · {u.JobTitle}")}{(u.HomeCity is null ? "" : $" · {u.HomeCity}")}", u.Role == Role.Viewer ? "Sales reps & read-only logins" : "Team")).ToArray() },
            new() { Name = "speakerId", Label = "Speaker", Type = FieldType.Ref, Required = true, CreateOnly = true, Wide = true, Show = new("personType", ["speaker"]),
                Options = c.Lookups.Speakers.Where(s => onEvent.All(x => x.SpeakerId != s.Id)).Select(s => new Opt(s.Id, string.Join(" · ", new[] { s.Name, s.Organisation, s.Country }.Where(v => !string.IsNullOrEmpty(v))))).ToArray() },
            new() { Name = "newName", Label = "Name", Required = true, Local = true, CreateOnly = true, Show = new("personType", ["newSpeaker"]) },
            new() { Name = "newTitle", Label = "Job title", Local = true, CreateOnly = true, Show = new("personType", ["newSpeaker"]) },
            new() { Name = "newOrganisation", Label = "Organisation", Local = true, CreateOnly = true, Show = new("personType", ["newSpeaker"]) },
            new() { Name = "newEmail", Label = "Email", Local = true, CreateOnly = true, Show = new("personType", ["newSpeaker"]) },
            new() { Name = "newCountry", Label = "Based in (country)", Local = true, CreateOnly = true,
                Suggestions = EventOptions.Countries.Keys.Order().ToArray(), Show = new("personType", ["newSpeaker"]) },
            new() { Name = "name", Label = "Name", Required = true, Show = p is null ? new("personType", ["name"]) : null },
            new() { Name = "group", Label = "Group", Type = FieldType.Enum, EnumType = typeof(PersonGroup), NoEmpty = true, Options = Enum.GetValues<PersonGroup>().Select(g => new Opt(Fmt.Code(g), GroupLabel(g))).ToArray() },
            new() { Name = "status", Label = "Status", Type = FieldType.Enum, EnumType = typeof(AttendanceStatus), NoEmpty = true, Hint = "Declined = greyed out, left out of every count and cost" },
            new() { Name = "eventRole", Label = "Role at event", Suggestions = StaffRoles, Placeholder = "e.g. Stand staff" },
            new() { Name = "team", Label = "Team", Suggestions = Teams },
            new() { Name = "badgeTitle", Label = "Title on badge" },
            new() { Name = "basedIn", Label = "Based in" },
            Field.H("Days & dinner"),
            new() { Name = "days", Label = "Conference days", Type = FieldType.DayMap, DayKeys = PlanCalculator.EventDays(e), DayDefault = "TBC", Hint = "TBC is shown but never costed." },
            Ynt("dinner", "Speaker & VIP dinner"),
            new() { Name = "dietary", Label = "Dietary needs" },
            Field.H("Where they sleep"),
            new() { Name = "stay", Label = "Stays at", Type = FieldType.Enum, EnumType = typeof(StayType), Placeholder = "Not decided", Options = Enum.GetValues<StayType>().Select(x => new Opt(Fmt.Code(x), StayLabels[Fmt.Code(x)])).ToArray() },
            new() { Name = "hotelId", Label = "Hotel / house", Type = FieldType.Ref, Placeholder = "Not chosen yet", Show = awayShow, Options = hotelCard, Empty = "Add the hotel first (Hotels view)" },
            new() { Name = "roomType", Label = "Room type", Suggestions = RoomTypes, Show = awayShow },
            new() { Name = "sharingWithId", Label = "Sharing with", Type = FieldType.Ref, Placeholder = "Own room", Show = awayShow,
                Options = onEvent.Where(x => x.Id != p?.Id && IsAway(x.Stay)).Select(x => new Opt(x.Id, x.Name)).ToArray() },
            new() { Name = "rooms", Label = "Rooms", Type = FieldType.Int, Show = awayShow, Hint = "0 if they share someone else's room" },
            new() { Name = "nights", Label = "Nights", Type = FieldType.DayMap, DayKeys = PlanCalculator.EventNights(e), DayDefault = "TBC", Show = awayShow },
            new() { Name = "extraNights", Label = "Extra nights", Type = FieldType.Int, Show = awayShow, Hint = "Nights outside the event" },
            Ynt("hotelBooked", "Hotel booked?", awayShow),
            new() { Name = "hotelBookingRef", Label = "Booking ref", Show = awayShow },
            Field.H("Travel"),
            new() { Name = "travelMode", Label = "Travel", Type = FieldType.Enum, EnumType = typeof(TravelMode), Placeholder = "Not decided" },
            Ynt("travelBooked", "Travel booked?", new("travelMode", ["FLIGHT", "TRAIN", "CAR"])),
            new() { Name = "arrival", Label = "Arrives", Placeholder = "e.g. Thu 14 Jan 17:25 SK1502", Show = travelShow },
            new() { Name = "departure", Label = "Leaves", Placeholder = "e.g. Sun 17 Jan 19:40", Show = travelShow },
            new() { Name = "travelCost", Label = $"Travel cost ({c.Currency})", Type = FieldType.Money, IsMoney = true, Show = travelShow, Hint = "Goes straight into the budget (no VAT)" },
            Field.H("Speaker"),
            new() { Name = "fee", Label = $"Fee ({c.Currency})", Type = FieldType.Money, IsMoney = true, Hint = "Goes into the budget as speaker fees. A blank fee for a new speaker assignment uses their default in the same currency." },
            new() { Name = "contractSigned", Label = "Contract", Type = FieldType.Bool, CheckLabel = "Signed", Show = speakerShow },
            new() { Name = "bioReceived", Label = "Bio & photo", Type = FieldType.Bool, CheckLabel = "Received", Show = speakerShow },
            new() { Name = "avNeeds", Label = "AV needs", Placeholder = "e.g. Clicker, lapel mic", Show = speakerShow },
            new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
        ];
    }

    private static async Task PrepareStaff(SaveCtx s)
    {
        var d = s.Data;
        var db = s.Db;
        if (s.Creating && s.Body.GetValueOrDefault("personType") as string == "newSpeaker")
        {
            var name = (s.Body.GetValueOrDefault("newName") as string)?.Trim();
            if (string.IsNullOrEmpty(name)) throw new UserError("A new speaker needs a name");
            var country = s.Body.GetValueOrDefault("newCountry") as string;
            if (country?.Length > 100) throw new UserError("Enter a country name of 100 characters or fewer");
            var sp = new Speaker { Name = name, Title = s.Body.GetValueOrDefault("newTitle") as string, Organisation = s.Body.GetValueOrDefault("newOrganisation") as string, Email = s.Body.GetValueOrDefault("newEmail") as string, Country = country };
            db.Speakers.Add(sp);
            await db.SaveChangesAsync();
            d["speakerId"] = sp.Id;
            d["name"] = sp.Name;
            if (d.GetValueOrDefault("basedIn") is null) d["basedIn"] = sp.Country;
            d["group"] = PersonGroup.Speaker;
        }
        if (s.Creating && d.GetValueOrDefault("userId") is string uid)
        {
            var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == uid) ?? throw new UserError("That team member no longer exists");
            if (d.GetValueOrDefault("name") is null) d["name"] = u.Name;
            if (d.GetValueOrDefault("basedIn") is null) d["basedIn"] = u.HomeCity;
            if (d.GetValueOrDefault("dietary") is null) d["dietary"] = u.Dietary;
            if (d.GetValueOrDefault("badgeTitle") is null) d["badgeTitle"] = u.JobTitle;
        }
        if (s.Creating && d.GetValueOrDefault("speakerId") is string sid)
        {
            var sp = await db.Speakers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid) ?? throw new UserError("That speaker no longer exists");
            if (d.GetValueOrDefault("name") is null) d["name"] = sp.Name;
            if (d.GetValueOrDefault("basedIn") is null) d["basedIn"] = sp.Country;
            if (s.Sent("fee") && d.GetValueOrDefault("fee") is null && sp.FeeCurrency == s.Event.Currency)
                d["fee"] = sp.DefaultFee;
            if (d.GetValueOrDefault("badgeTitle") is null) d["badgeTitle"] = sp.Title;
            if (d.GetValueOrDefault("group") is null or PersonGroup.Staff) d["group"] = PersonGroup.Speaker;
        }
        if (s.Merged("name") is not string { Length: > 0 }) throw new UserError("Pick a team member or speaker, or type a name");
        var id = s.Existing?.GetValueOrDefault("id") as string;
        if (s.Merged("sharingWithId") is string share && share == id) throw new UserError("Someone can't share a room with themselves");
        if (d.GetValueOrDefault("hotelId") is string hid && !await db.Hotels.AnyAsync(h => h.Id == hid && h.EventId == s.Event.Id)) throw new UserError("Choose a hotel for this event");
        if (d.GetValueOrDefault("sharingWithId") is string sw && !await db.EventStaff.AnyAsync(x => x.Id == sw && x.EventId == s.Event.Id)) throw new UserError("Choose someone on this event to share with");
        if (d.GetValueOrDefault("hotelBooked") is YesNoTbc.Yes && IsAway(s.Merged("stay") as StayType?) && s.Merged("hotelId") is null) throw new UserError("Assign the hotel before marking the stay booked");
        if (d.ContainsKey("hotelId") && d["hotelId"] is null) { d["hotelBooked"] = YesNoTbc.No; d["hotelBookingRef"] = null; }
        // Sharing someone else's room = no room of their own
        if (d.GetValueOrDefault("sharingWithId") is string && !s.Sent("rooms")) d["rooms"] = 0;
    }

    public static readonly RecordKind Staff = new()
    {
        Key = "staff", Path = "staff", Noun = "person", Entity = typeof(EventStaff), EntityName = "EventStaff", Tab = "staff", Anchor = "p",
        Title = "Add someone to the event", EditTitle = r => ((EventStaff)r).Name, SubmitLabel = "Add to the event",
        Subtitle = c => c.Row is EventStaff p ? string.Join(" · ", new[] { GroupLabel(p.Group), p.EventRole }.Where(x => !string.IsNullOrEmpty(x))) : "Team, speakers, VIPs, guests and sales reps",
        DeleteLabel = "Remove from event", DeleteQuestion = "Take this person off the event completely? To keep them on the list but out of every count and cost, set their status to Declined instead.",
        Duplicate = "That person is already on this event",
        Perms = { [Role.Staff] = OwnRow }, OwnRule = OwnRow,
        Fields = StaffFields,
        Defaults = c => new()
        {
            ["personType"] = "user", ["group"] = PersonGroup.Staff, ["status"] = AttendanceStatus.Invited, ["dinner"] = YesNoTbc.Tbc, ["rooms"] = 1, ["extraNights"] = 0,
            ["hotelBooked"] = YesNoTbc.No, ["travelBooked"] = YesNoTbc.No,
            ["days"] = DayJson(PlanCalculator.EventDays(c.Event), "TBC"), ["nights"] = DayJson(PlanCalculator.EventNights(c.Event), "TBC"),
        },
        Prepare = PrepareStaff,
        Describe = (r, _) => Task.FromResult(((EventStaff)r).Name),
    };

    // Just the stay of one person (Hotels view)
    private static readonly string[] StayFields = ["stay", "hotelId", "roomType", "sharingWithId", "rooms", "nights", "extraNights", "hotelBooked", "hotelBookingRef"];
    public static readonly RecordKind HotelStay = new()
    {
        Key = "hotel-stay", Path = "staff", Noun = "hotel stay", Entity = typeof(EventStaff), EntityName = "EventStaff", Tab = "staff", Anchor = "p", NoDelete = true,
        Title = "Hotel stay", EditTitle = r => $"Hotel stay · {((EventStaff)r).Name}",
        Perms = { [Role.Staff] = OwnRow }, OwnRule = OwnRow,
        Fields = c => StaffFields(c).Where(f => StayFields.Contains(f.Name)).ToList(),
        Prepare = PrepareStaff,
        Describe = (r, _) => Task.FromResult(((EventStaff)r).Name),
    };

    public static readonly RecordKind Hotels = new()
    {
        Key = "hotels", Path = "hotels", Noun = "hotel", Entity = typeof(Hotel), EntityName = "Hotel", Tab = "staff", Anchor = "h",
        Title = "Add a hotel or house", EditTitle = r => ((Hotel)r).Name, SubmitLabel = "Add hotel",
        DeleteQuestion = "Remove this hotel? Guests staying here are kept, with no hotel chosen.",
        Fields = c =>
        [
            new() { Name = "name", Label = "Name", Required = true, Wide = true },
            new() { Name = "role", Label = "Used for", Suggestions = HotelRoles },
            new() { Name = "address", Label = "Address" },
            new() { Name = "isFree", Label = "Cost", Type = FieldType.Bool, CheckLabel = "No cost (our own house / apartment)" },
            new() { Name = "packagePrice", Label = $"Package price incl. VAT ({c.Currency})", Type = FieldType.Money, IsMoney = true, Show = new("isFree", ["true"], Not: true) },
            new() { Name = "packageNights", Label = "Room nights in the package", Type = FieldType.Int, Show = new("isFree", ["true"], Not: true), Hint = "Rate per night = package ÷ nights" },
            new() { Name = "bookingRef", Label = "Booking ref" },
            new() { Name = "contact", Label = "Contact" },
            new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
        ],
        Prepare = s =>
        {
            if (s.Merged("packagePrice") is not null && s.Merged("packageNights") is null or 0 && s.Merged("isFree") is not true)
                throw new UserError("How many room nights does the package price cover?");
            return Task.CompletedTask;
        },
        BeforeDelete = async s =>
        {
            var id = (string)s.Existing!["id"]!;
            await s.Db.EventStaff.Where(p => p.HotelId == id).ExecuteUpdateAsync(x => x.SetProperty(p => p.HotelBooked, YesNoTbc.No).SetProperty(p => p.HotelBookingRef, (string?)null));
        },
        Describe = (r, _) => Task.FromResult(((Hotel)r).Name),
    };

    public static readonly RecordKind TravelLegs = new()
    {
        Key = "travel-legs", Path = "travel-legs", Noun = "travel booking", Entity = typeof(TravelLeg), EntityName = "TravelLeg", Tab = "staff", Anchor = "tl",
        Title = "Add travel booking", EditTitle = _ => "Edit travel booking", SubmitLabel = "Add booking",
        Fields = c =>
        [
            new() { Name = "personId", Label = "Traveller", Type = FieldType.Ref, Required = true, Options = c.Event.Staff.Where(p => p.Status != AttendanceStatus.Declined || p.Id == (c.Row as TravelLeg)?.PersonId).OrderBy(p => p.Name).Select(p => new Opt(p.Id, p.Name)).ToArray() },
            new() { Name = "type", Label = "Transport", Type = FieldType.Enum, EnumType = typeof(TravelMode), Required = true, Options = [new("FLIGHT", "Flight"), new("TRAIN", "Train"), new("CAR", "Car")] },
            new() { Name = "fromLocation", Label = "From", Required = true, Placeholder = "City, airport or station" },
            new() { Name = "toLocation", Label = "To", Required = true, Placeholder = "City, airport or station" },
            new() { Name = "departAt", Label = "Departure (UTC)", Type = FieldType.DateTime },
            new() { Name = "arriveAt", Label = "Arrival (UTC)", Type = FieldType.DateTime },
            new() { Name = "carrier", Label = "Airline or operator" },
            new() { Name = "serviceNo", Label = "Flight or service number" },
            new() { Name = "bookingRef", Label = "Booking reference" },
            new() { Name = "status", Label = "Booking status", Type = FieldType.Enum, EnumType = typeof(BookingStatus), Required = true },
            new() { Name = "cost", Label = $"Cost ({c.Currency})", Type = FieldType.Money, IsMoney = true, Hint = "The price for this journey. Enter a return fare on just one leg." },
            new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
        ],
        Defaults = c => new() { ["type"] = TravelMode.Flight, ["status"] = BookingStatus.ToBook, ["toLocation"] = c.Event.City ?? "" },
        Prepare = async s =>
        {
            var pid = s.Merged("personId") as string;
            if (!await s.Db.EventStaff.AnyAsync(p => p.Id == pid && p.EventId == s.Event.Id)) throw new UserError("Choose a traveller from this event");
            if (s.Merged("arriveAt") is DateTime arr && (s.Merged("departAt") is not DateTime dep || arr <= dep)) throw new UserError("Arrival must be after departure");
            if (s.Merged("status") is BookingStatus.Booked or BookingStatus.Confirmed && s.Merged("departAt") is null) throw new UserError("Enter a departure time for a booked journey");
        },
        Describe = async (r, db) =>
        {
            var t = (TravelLeg)r;
            var who = await db.EventStaff.Where(p => p.Id == t.PersonId).Select(p => p.Name).FirstOrDefaultAsync();
            return $"{who}: {t.FromLocation} → {t.ToLocation}";
        },
    };

    // ── Food ──
    public static readonly RecordKind Catering = new()
    {
        Key = "catering", Path = "catering", Noun = "catering order", Entity = typeof(CateringOrder), EntityName = "CateringOrder", Tab = "food", Anchor = "c",
        Title = "Add catering", EditTitle = _ => "Catering order", SubmitLabel = "Add order",
        Fields = c =>
        {
            var registered = c.Event.Attendees.Count(a => a.Payment is not (PaymentStatus.Cancelled or PaymentStatus.RecordingsOnly));
            return
            [
                new() { Name = "date", Label = "Date", Type = FieldType.Date, Required = true },
                new() { Name = "mealType", Label = "Meal", Type = FieldType.Enum, EnumType = typeof(MealType), Required = true },
                new() { Name = "supplierId", Label = "Supplier", Type = FieldType.Ref, Placeholder = "None", Options = c.Lookups.Suppliers.Select(x => new Opt(x.Id, x.Name, x.Category)).ToArray() },
                Field.Of<BookingStatus>("status", "Status"),
                new() { Name = "headcount", Label = "Headcount", Type = FieldType.Int, Required = true, Min = 1, Hint = $"Registrations + team: {registered + c.Event.Staff.Count(p => p.Status != AttendanceStatus.Declined)}" },
                new() { Name = "costPerHead", Label = "Cost per head", Type = FieldType.Money, IsMoney = true },
                new() { Name = "totalCost", Label = "Total cost", Type = FieldType.Money, IsMoney = true, Hint = "Empty = headcount × price per head" },
                new() { Name = "currency", Label = "Currency", Type = FieldType.Currency, Options = Currencies(c.Event), NoEmpty = true },
                new() { Name = "dietaryNotes", Label = "Dietary notes", Type = FieldType.Textarea, Wide = true, Hint = DietarySummary(c.Event) is { Length: > 0 } ds ? $"From registrations and team: {ds}" : null },
                new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
            ];
        },
        Defaults = c => new() { ["status"] = BookingStatus.ToBook, ["currency"] = c.Event.Currency, ["date"] = c.Event.StartDate },
        Prepare = s =>
        {
            // No total typed in → headcount × price per head
            if (s.Data.GetValueOrDefault("totalCost") is null && s.Merged("costPerHead") is decimal per && s.Merged("headcount") is int n) s.Data["totalCost"] = per * n;
            return Task.CompletedTask;
        },
        Describe = (r, _) => { var o = (CateringOrder)r; return Task.FromResult($"{Fmt.Label(o.MealType)} on {o.Date.ToString("d MMM", Values.Inv)} for {o.Headcount}"); },
    };

    public static string DietarySummary(Event e) => string.Join(", ",
        e.Attendees.Select(a => a.Dietary).Concat(e.Staff.Where(p => p.Status != AttendanceStatus.Declined).Select(p => p.Dietary))
            .Where(d => !string.IsNullOrWhiteSpace(d)).GroupBy(d => d!).Select(g => $"{g.Count()}× {g.Key}"));

    // ── Agenda ──
    public static readonly RecordKind Sessions = new()
    {
        Key = "sessions", Path = "sessions", Noun = "session", Entity = typeof(Session), EntityName = "Session", Tab = "agenda", Anchor = "s",
        Title = "Add a session", EditTitle = r => ((Session)r).Title, SubmitLabel = "Add to agenda",
        Fields = c =>
        [
            new() { Name = "title", Label = "Title", Required = true, Wide = true },
            Field.Of<SessionType>("type", "Type"),
            new() { Name = "room", Label = "Room", Suggestions = c.Event.Sessions.Select(s => s.Room).OfType<string>().Distinct().ToArray() },
            new() { Name = "startsAt", Label = $"Starts ({Tz.City(c.Event.Timezone)} time)", Type = FieldType.DateTime, EventZone = true, Required = true },
            new() { Name = "endsAt", Label = $"Ends ({Tz.City(c.Event.Timezone)} time)", Type = FieldType.DateTime, EventZone = true, Required = true },
            new() { Name = "timeLabel", Label = "Time note", Placeholder = "e.g. Evening, TBC", Hint = "Shown instead of the time" },
            new() { Name = "speakerIds", Label = "Speakers", Type = FieldType.Multi, Local = true, Wide = true, Empty = "Add speakers to the event first (Speakers card)",
                Options = c.Event.Staff.Where(p => p.SpeakerId is not null && p.Status != AttendanceStatus.Declined).Select(p => new Opt(p.SpeakerId!, p.Name)).ToArray() },
            new() { Name = "slidesReceived", Label = "Slides", Type = FieldType.Bool, CheckLabel = "Received" },
            new() { Name = "recorded", Label = "Recording", Type = FieldType.Bool, CheckLabel = "Recorded (sold as a recording)" },
            new() { Name = "track", Label = "Track" },
            new() { Name = "capacity", Label = "Capacity", Type = FieldType.Int },
            new() { Name = "cpdPoints", Label = "CPD points", Type = FieldType.Float, Step = "0.5" },
            new() { Name = "isPublic", Label = "Public agenda", Type = FieldType.Bool, CheckLabel = "Show on the public agenda" },
            new() { Name = "description", Label = "Description", Type = FieldType.Textarea, Wide = true },
            new() { Name = "notes", Label = "Notes for the team", Type = FieldType.Textarea, Wide = true },
        ],
        Defaults = c =>
        {
            var start = Tz.ToUtc(Tz.Local(c.Event.StartDate, c.Event.Timezone).Date.AddHours(9), c.Event.Timezone);
            return new() { ["type"] = SessionType.Talk, ["isPublic"] = true, ["recorded"] = true, ["startsAt"] = start, ["endsAt"] = start.AddMinutes(45), ["speakerIds"] = new List<string>() };
        },
        Load = async (db, row) => await db.Entry((Session)row).Collection(s => s.Speakers).LoadAsync(),
        LocalValue = (row, name) => name == "speakerIds" ? ((Session)row).Speakers.Select(x => x.SpeakerId).ToList() : null,
        Prepare = s =>
        {
            if (s.Merged("endsAt") is DateTime end && s.Merged("startsAt") is DateTime start && end <= start) throw new UserError("The session must end after it starts");
            return Task.CompletedTask;
        },
        // Speakers on the session: replaced as a set when sent
        AfterSave = async s =>
        {
            if (s.Body.GetValueOrDefault("speakerIds") is not List<string> want) return false;
            var id = ((Session)s.Row!).Id;
            var have = await s.Db.SessionSpeakers.Where(x => x.SessionId == id).Select(x => x.SpeakerId).ToListAsync();
            if (have.ToHashSet().SetEquals(want)) return false;
            await s.Db.SessionSpeakers.Where(x => x.SessionId == id).ExecuteDeleteAsync();
            foreach (var sp in want.Distinct()) s.Db.SessionSpeakers.Add(new SessionSpeaker { SessionId = id, SpeakerId = sp, Role = "Speaker" });
            await s.Db.SaveChangesAsync();
            if (!s.Creating) s.ExtraLog.Add($"Speakers of \"{((Session)s.Row!).Title}\" changed");
            return true;
        },
        Describe = (r, _) => Task.FromResult($"\"{((Session)r).Title}\""),
    };

    // ── Event materials ──
    public static readonly RecordKind Kit = new()
    {
        Key = "kit", Path = "kit", Noun = "item", Entity = typeof(EventKitItem), EntityName = "EventKitItem", Tab = "kit", Anchor = "k",
        Title = "Add something to print or buy", SubmitLabel = "Add to the list", DeleteLabel = "Remove from the list",
        EditTitle = r => ((EventKitItem)r).CatalogueItem?.Name ?? ((EventKitItem)r).ItemName ?? "Item",
        Subtitle = c => c.Row is EventKitItem k ? k.CatalogueItem?.Sku ?? "Not in the catalogue" : "Not in the catalogue - e.g. a handout to print, tape, a blender. For catalogue items use + Add from catalogue",
        Perms = { [Role.Staff] = Perm.Everything },
        Fields = c =>
        {
            var k = c.Row as EventKitItem;
            var days = Math.Min(7, (int)Math.Round((c.Event.EndDate.Date - c.Event.StartDate.Date).TotalDays) + 1);
            Opt[] boxes = [new("pre", "Before the event"), new("", "Whole event"), .. Enumerable.Range(1, days).Select(i => new Opt(i.ToString(), $"Day {i} box"))];
            var stock = k?.CatalogueItem is { Kind: MaterialKind.Stock or MaterialKind.Consumable } ci ? $"{ci.StockOnHand} owned" : null;
            return
            [
                new() { Name = "itemName", Label = k?.CatalogueItem is null ? "Item" : "Name on the materials list", Required = k?.CatalogueItem is null, Wide = true, Placeholder = "e.g. Extension leads, gaffer tape" },
                new() { Name = "quantity", Label = "Quantity", Type = FieldType.Int, Required = true, Min = 1, Hint = stock },
                new() { Name = "dayBox", Label = "Box", Type = FieldType.Ref, Options = boxes, NoEmpty = true },
                new() { Name = "group", Label = "Section", Placeholder = "e.g. Seat drops, Banners", Suggestions = Sections.Concat(c.Event.Kit.Select(x => x.Group).OfType<string>()).Distinct().ToArray() },
                new() { Name = "packingZone", Label = "Packing zone", Suggestions = Zones },
                new() { Name = "currentlyAt", Label = "Currently at", Type = FieldType.Ref, Placeholder = "Not known yet", Options = Locations(c.Event.City) },
                new() { Name = "qtyHave", Label = "We have", Type = FieldType.Int, Hint = "To print / order = needed − have" },
                new() { Name = "previousQty", Label = "Used last time", Placeholder = "e.g. 150, All, Not needed" },
                new() { Name = "ownerId", Label = "Owner", Type = FieldType.Ref, Placeholder = "Nobody yet", Options = UserOpts(c) },
                new() { Name = "cost", Label = $"Cost incl. VAT ({c.Currency})", Type = FieldType.Money, IsMoney = true, Hint = "Goes into the budget (event materials, or speaker gifts)" },
                new() { Name = "timing", Label = "When", Placeholder = "e.g. Lunch, First thing", Suggestions = ["First thing", "Start", "Break am", "Lunch", "Break pm", "End of day"] },
                new() { Name = "boxLabel", Label = "Packed in", Placeholder = "e.g. BOX-L-003" },
                Field.Of<KitStatus>("status", "Status"),
                new() { Name = "quantityReturned", Label = "Came back", Type = FieldType.Int, EditOnly = true },
                new() { Name = "quantityLeftover", Label = "Unused, counted back", Type = FieldType.Int, EditOnly = true },
                new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
                .. (c.CanOverrideClash && k?.CatalogueItemId is not null
                    ? new[] { new Field { Name = "allowMaterialClash", Label = "Stock clash", Type = FieldType.Bool, Local = true, CheckLabel = "Approve even if another event is left short (only you can)" } } : []),
            ];
        },
        Defaults = _ => new() { ["quantity"] = 1, ["dayBox"] = "", ["status"] = KitStatus.Requested },
        Load = async (db, row) => await db.Entry((EventKitItem)row).Reference(k => k.CatalogueItem).LoadAsync(),
        // A line is either a catalogue item or a free-text item that isn't in the catalogue
        Prepare = s =>
        {
            if (s.Merged("catalogueItemId") is null && s.Merged("itemName") is null) throw new UserError("Pick an item from the catalogue or type what it is");
            if (s.Merged("dayBox") is string box && box.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(box, "^(pre|[1-7])$")) throw new UserError("Pick a day box");
            if (s.Merged("quantityReturned") is int back && s.Merged("quantity") is int q && back > q) throw new UserError("More returned than were sent");
            if (s.Merged("quantityLeftover") is int left && s.Merged("quantity") is int q2 && left > q2) throw new UserError("More counted back than were sent");
            return Task.CompletedTask;
        },
        // Catalogue stock is booked by date: a change that leaves another event short is refused (Services/MaterialBookings.cs)
        Guard = (s, work) => Services.MaterialBookings.ProtectAsync(s.Db, s.Me, [s.Merged("catalogueItemId") as string], s.Event.Id, s.Body.GetValueOrDefault("allowMaterialClash") is true, work),
        Describe = async (r, db) =>
        {
            var k = (EventKitItem)r;
            var name = k.CatalogueItemId is null ? k.ItemName : await db.CatalogueItems.Where(c => c.Id == k.CatalogueItemId).Select(c => c.Name).FirstOrDefaultAsync();
            return $"{k.Quantity}× {name}";
        },
    };

    public static readonly RecordKind StockLines = new()
    {
        Key = "stock-lines", Path = "stock-lines", Noun = "stock line", Entity = typeof(StockLine), EntityName = "StockLine", Tab = "kit", Anchor = "sl",
        Title = "Add stock to sell", EditTitle = r => ((StockLine)r).Product?.Name ?? "Stock line", SubmitLabel = "Add to the list",
        Subtitle = c => c.Row is StockLine sl ? string.Join(" · ", new[] { sl.Product?.Manufacturer, sl.Product?.Size }.Where(x => !string.IsNullOrEmpty(x))) : "Prices come from the product in VMS",
        Duplicate = "That product is already on the stock list - edit the existing line",
        Perms = { [Role.Staff] = Perm.Everything },
        Fields = c =>
        {
            var onList = c.Event.StockLines.Select(x => x.ProductId).ToHashSet();
            var wh = new ShowIf("source", ["WAREHOUSE"]);
            return
            [
                new() { Name = "productId", Label = "Product", Type = FieldType.Ref, Required = true, CreateOnly = true, Wide = true,
                    Options = c.Lookups.Products.Where(p => !onList.Contains(p.Id) && p.Category == "Supplement").Select(p => new Opt(p.Id, p.Name + (p.Size is null ? "" : $" · {p.Size}"), p.Manufacturer ?? "Other")).ToArray() },
                new() { Name = "source", Label = "Comes from", Type = FieldType.Enum, EnumType = typeof(StockSource), NoEmpty = true, Options = [new("WAREHOUSE", "Our warehouse"), new("DIRECT", "Direct from the supplier")] },
                new() { Name = "toConfirm", Label = "Status", Type = FieldType.Bool, CheckLabel = "Still to confirm" },
                new() { Name = "bin", Label = "Bin", Placeholder = "e.g. A-E-06", Show = wh },
                new() { Name = "inBin", Label = "In the bin (last count)", Type = FieldType.Int, Show = wh },
                new() { Name = "fromPreviousEvent", Label = "Coming back from the last event", Type = FieldType.Int, Show = wh },
                new() { Name = "shipFromWarehouse", Label = "Ship from the warehouse", Type = FieldType.Int, Show = wh },
                new() { Name = "directQty", Label = "Qty from the supplier", Type = FieldType.Int, Show = new("source", ["DIRECT"]) },
                new() { Name = "note", Label = "Note", Placeholder = "e.g. Tasters, not for sale", Wide = true },
            ];
        },
        Defaults = _ => new() { ["source"] = StockSource.Warehouse, ["fromPreviousEvent"] = 0, ["shipFromWarehouse"] = 0 },
        Load = async (db, row) => await db.Entry((StockLine)row).Reference(x => x.Product).LoadAsync(),
        Prepare = s =>
        {
            if (s.Merged("source") is StockSource.Direct) { s.Data["shipFromWarehouse"] = 0; s.Data["bin"] = null; }
            if (s.Merged("inBin") is int bin && s.Merged("shipFromWarehouse") is int ship && ship > bin) throw new UserError($"Only {bin} in the bin - can't ship {ship}");
            return Task.CompletedTask;
        },
        Describe = async (r, db) => await db.Products.Where(p => p.Id == ((StockLine)r).ProductId).Select(p => p.Name).FirstOrDefaultAsync() ?? "product",
    };

    // ── Pricing & orders ──
    public static readonly RecordKind Offers = new()
    {
        Key = "offers", Path = "offers", Noun = "offer", Entity = typeof(EventOffer), EntityName = "EventOffer", Tab = "sales", Anchor = "o",
        Title = "Add an event offer", EditTitle = r => ((EventOffer)r).Product?.Name ?? "Offer", SubmitLabel = "Add offer",
        Duplicate = "That product already has an offer at this event - edit the existing one",
        Fields = c =>
        [
            new() { Name = "productId", Label = "Product", Type = FieldType.Ref, Required = true, CreateOnly = true, Wide = true,
                Options = c.Lookups.Products.Where(p => c.Event.Offers.All(o => o.ProductId != p.Id)).Select(p => new Opt(p.Id, $"{p.Name} · list {Fmt.Money(p.ListPrice, p.Currency, 2)}")).ToArray() },
            new() { Name = "eventPrice", Label = $"Event price ({c.Currency})", Type = FieldType.Money, IsMoney = true, Required = true,
                Hint = c.Row is EventOffer o && o.Product is { } p ? (p.Currency != c.Currency ? $"List price {Fmt.Money(p.ListPrice, p.Currency, 2)}"
                    : $"List price {Fmt.Money(p.ListPrice, p.Currency, 2)}{(p.ListPrice > 0 ? $" · {Math.Round((1 - o.EventPrice / p.ListPrice) * 100)}% off" : "")}") : null },
            new() { Name = "promoCode", Label = "Promo code", Placeholder = "e.g. PRACS27", Hint = "Shown as an orange flash on the price sheet" },
            new() { Name = "validUntil", Label = "Valid until", Type = FieldType.Date },
            new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
        ],
        Defaults = c => new() { ["validUntil"] = c.Event.EndDate },
        Load = async (db, row) => await db.Entry((EventOffer)row).Reference(x => x.Product).LoadAsync(),
        Prepare = s =>
        {
            if (s.Data.GetValueOrDefault("promoCode") is string code) s.Data["promoCode"] = System.Text.RegularExpressions.Regex.Replace(code.ToUpperInvariant(), @"\s+", "");
            return Task.CompletedTask;
        },
        Describe = async (r, db) =>
        {
            var o = (EventOffer)r;
            var name = await db.Products.Where(p => p.Id == o.ProductId).Select(p => p.Name).FirstOrDefaultAsync();
            return $"{name}{(o.PromoCode is null ? "" : $" ({o.PromoCode})")}";
        },
    };

    public static readonly RecordKind Exhibitors = new()
    {
        Key = "exhibitors", Path = "exhibitors", Noun = "stand", Entity = typeof(Exhibitor), EntityName = "Exhibitor", Tab = "sales", Anchor = "x",
        Title = "Add a stand", EditTitle = r => $"Stand {((Exhibitor)r).StandNumber}", Subtitle = c => (c.Row as Exhibitor)?.Company, SubmitLabel = "Add stand",
        Perms = { [Role.Finance] = new(Fields: ["invoiced", "paid", "feeExclVat"]) },
        Fields = c =>
        {
            var cap = c.Event.StandCapacity is > 0 ? c.Event.StandCapacity.Value : 12;
            var taken = c.Event.Exhibitors.Where(x => x.Id != (c.Row as Exhibitor)?.Id).Select(x => x.StandNumber).ToHashSet();
            var notOwn = new ShowIf("isOwnStand", ["true"], Not: true);
            return
            [
                new() { Name = "standNumber", Label = "Stand", Type = FieldType.Ref, Required = true, NoEmpty = true,
                    Options = Enumerable.Range(1, cap).Select(i => i.ToString()).Append("Extra")
                        .Select(x => new Opt(x, x == "Extra" ? "Extra (outside the plan)" : $"Stand {x}{(taken.Contains(x) ? " (taken)" : "")}", null, taken.Contains(x))).ToArray() },
                new() { Name = "company", Label = "Company", Placeholder = "Empty = stand still free" },
                new() { Name = "isOwnStand", Label = "Ours", Type = FieldType.Bool, CheckLabel = "A Nordic brand's own stand (no fee)" },
                new() { Name = "contactPerson", Label = "Contact" },
                new() { Name = "email", Label = "Email" },
                new() { Name = "phone", Label = "Phone" },
                new() { Name = "feeExclVat", Label = $"Fee excl. VAT ({c.Currency})", Type = FieldType.Money, IsMoney = true, Show = notOwn },
                Ynt("invoiced", "Invoiced", notOwn),
                Ynt("paid", "Paid", notOwn),
                new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
            ];
        },
        Defaults = c =>
        {
            var cap = c.Event.StandCapacity is > 0 ? c.Event.StandCapacity.Value : 12;
            var taken = c.Event.Exhibitors.Select(x => x.StandNumber).ToHashSet();
            return new() { ["standNumber"] = Enumerable.Range(1, cap).Select(i => i.ToString()).FirstOrDefault(x => !taken.Contains(x)) ?? "Extra", ["invoiced"] = YesNoTbc.No, ["paid"] = YesNoTbc.No };
        },
        Prepare = async s =>
        {
            if (s.Merged("email") is string mail && !Email.IsMatch(mail)) throw new UserError("That email address doesn't look right");
            if (s.Merged("isOwnStand") is true) s.Data["feeExclVat"] = null;
            if (s.Data.GetValueOrDefault("standNumber") is string stand && stand != "Extra")
            {
                var id = s.Existing?.GetValueOrDefault("id") as string;
                var dupe = await s.Db.Exhibitors.Where(x => x.EventId == s.Event.Id && x.StandNumber == stand && x.Id != id).Select(x => new { x.Company }).FirstOrDefaultAsync();
                if (dupe is not null) throw new UserError($"Stand {stand} is already on the list{(dupe.Company is null ? "" : $" ({dupe.Company})")}");
            }
        },
        Describe = (r, _) => { var x = (Exhibitor)r; return Task.FromResult($"stand {x.StandNumber}{(x.Company is null ? "" : $" - {x.Company}")}"); },
    };

    // ── Post-event ──
    private static Dictionary<Role, Perm> TeamAndFinance() => new() { [Role.Staff] = Perm.Everything, [Role.Finance] = Perm.Everything };

    public static readonly RecordKind Leads = new()
    {
        Key = "leads", Path = "leads", Noun = "lead", Entity = typeof(Lead), EntityName = "Lead", Tab = "post", Anchor = "l",
        Title = "Add a follow-up contact", EditTitle = r => ((Lead)r).Name, Subtitle = _ => "Someone from the event you plan to contact", SubmitLabel = "Add contact", DeleteLabel = "Remove contact",
        Perms = TeamAndFinance(),
        Fields = c =>
        [
            new() { Name = "name", Label = "Name", Required = true },
            new() { Name = "organisation", Label = "Clinic / company" },
            new() { Name = "email", Label = "Email" },
            new() { Name = "interest", Label = "Interested in", Placeholder = "e.g. DNA Health test for patients" },
            new() { Name = "rating", Label = "How hot?", Type = FieldType.Int, Placeholder = "Not rated",
                Options = [new("5", "●●●●● Ready to buy"), new("4", "●●●● Very interested"), new("3", "●●● Interested"), new("2", "●● Curious"), new("1", "● Cold")] },
            new() { Name = "status", Label = "Where it stands", Type = FieldType.Enum, EnumType = typeof(LeadStatus), NoEmpty = true,
                Options = [new("NEW", "New - not contacted yet"), new("CONTACTED", "Contacted"), new("MEETING_BOOKED", "Meeting booked"), new("FIRST_ORDER", "First order placed"), new("NOT_INTERESTED", "Not interested")] },
            new() { Name = "ownerName", Label = "Followed up by", Suggestions = c.Lookups.Users.Select(u => u.Name).ToArray() },
            new() { Name = "followUpDue", Label = "Follow up by", Type = FieldType.Date },
            new() { Name = "attendeeId", Label = "Delegate", Type = FieldType.Ref, Placeholder = "Not a registered delegate",
                Options = c.Event.Attendees.OrderBy(a => a.LastName).Select(a => new Opt(a.Id, $"{a.FirstName} {a.LastName}{(a.Organisation is null ? "" : $" · {a.Organisation}")}")).ToArray() },
            new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
        ],
        Defaults = c => new() { ["status"] = LeadStatus.New, ["ownerName"] = c.Me.Name, ["followUpDue"] = c.Event.EndDate.AddDays(7) },
        Prepare = async s =>
        {
            if (s.Merged("rating") is int r && r is < 1 or > 5) throw new UserError("How hot is 1 to 5");
            if (s.Merged("email") is string mail && !Email.IsMatch(mail)) throw new UserError("That email address doesn't look right");
            if (s.Merged("attendeeId") is string aid && !await s.Db.Attendees.AnyAsync(a => a.Id == aid && a.EventId == s.Event.Id)) throw new UserError("Pick a delegate from this event");
        },
        Describe = (r, _) => { var l = (Lead)r; return Task.FromResult($"{l.Name}{(l.Organisation is null ? "" : $" ({l.Organisation})")}"); },
        Summary = (verb, what, r, before) => before is not null && !Equals(r["status"], before["status"]) ? $"Lead {what} → {Fmt.Label(r["status"]).ToLowerInvariant()}" : $"{verb} lead: {what}",
    };

    public static readonly RecordKind Feedback = new()
    {
        Key = "feedback", Path = "feedback", Noun = "feedback", Entity = typeof(Feedback), EntityName = "Feedback", Tab = "post", Anchor = "f",
        Title = "Add feedback", EditTitle = _ => "Feedback", Subtitle = _ => "From a delegate, the team or a speaker", SubmitLabel = "Add feedback", DeleteLabel = "Remove feedback",
        Perms = TeamAndFinance(),
        Fields = c =>
        [
            new() { Name = "source", Label = "From", Type = FieldType.Ref, NoEmpty = true, Options = [new("ATTENDEE", "A delegate"), new("STAFF", "The team"), new("SPEAKER", "A speaker")] },
            new() { Name = "rating", Label = "Rating", Type = FieldType.Int, Required = true, Min = 1, Placeholder = "Choose…",
                Options = [new("5", "★★★★★ Excellent"), new("4", "★★★★ Good"), new("3", "★★★ OK"), new("2", "★★ Poor"), new("1", "★ Very poor")] },
            new() { Name = "nps", Label = "Would recommend (0-10)", Type = FieldType.Int, Hint = "9-10 = promoter, 0-6 = detractor" },
            new() { Name = "attendeeId", Label = "Delegate", Type = FieldType.Ref, Placeholder = "Anonymous", Show = new("source", ["ATTENDEE"]),
                Options = c.Event.Attendees.OrderBy(a => a.LastName).Select(a => new Opt(a.Id, $"{a.FirstName} {a.LastName}")).ToArray() },
            new() { Name = "comment", Label = "What they said", Type = FieldType.Textarea, Wide = true },
        ],
        Defaults = _ => new() { ["source"] = "ATTENDEE" },
        Prepare = s =>
        {
            if (s.Merged("rating") is int r && r > 5) throw new UserError("Rating is 1 to 5");
            if (s.Merged("nps") is int n && n > 10) throw new UserError("Would recommend is 0 to 10");
            return Task.CompletedTask;
        },
        Describe = (r, _) => { var f = (Feedback)r; return Task.FromResult($"{f.Rating}/5{(f.Comment is null ? "" : $" - \"{(f.Comment.Length > 40 ? f.Comment[..40] : f.Comment)}\"")}"); },
    };
}
