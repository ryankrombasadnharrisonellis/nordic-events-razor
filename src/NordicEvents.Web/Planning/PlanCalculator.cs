using System.Globalization;
using System.Text.Json;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Planning;

// Everything the system works out for an event plan: nights, hotel costs, ticket revenue, budget auto lines,
// the result, the overview numbers and the "needs attention" list. A line-by-line port of the Node app's
// server/lib/calc/plan.js (computePlan) - same rules, same wording, and the same JSON shape, so the parity
// tests can compare the two field by field. Arithmetic is in double, like JavaScript, so totals match exactly.
// Money is in the event's currency. Costs are entered incl. VAT; exhibitor fees excl. VAT; tickets incl. VAT.
public static class PlanCalculator
{
    private const long DayMs = 86_400_000;
    private static readonly CultureInfo GB = CultureInfo.GetCultureInfo("en-GB");
    public static readonly SessionType[] SessionTypes = [SessionType.Keynote, SessionType.Talk, SessionType.Panel, SessionType.Workshop, SessionType.Demo];

    private static double N(decimal? v) => v is null ? 0 : (double)v.Value;
    private static double? NOrNull(decimal? v) => v is null ? null : (double)v.Value;
    public static string DayKey(DateTime utc) => utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    // "Fri" / "Fri 15 Jan" for a day key
    public static string DayName(string k, string format = "ddd d MMM") => FromKey(k).ToString(format, GB);
    private static DateTime FromKey(string k) => DateTime.SpecifyKind(DateTime.ParseExact(k, "yyyy-MM-dd", CultureInfo.InvariantCulture), DateTimeKind.Utc);

    // { "2027-01-15": "YES" } jsonb maps
    public static Dictionary<string, string> Map(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            return doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(p => p.Name, p => p.Value.GetString()!);
        }
        catch (JsonException) { return []; }
    }
    // (map && map[key]) || fallback
    private static string? Yn(Dictionary<string, string> map, string key, string? fallback = null) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : fallback;

    // Every UTC calendar day from a to b, inclusive
    private static List<string> Range(DateTime a, DateTime b)
    {
        var list = new List<string>();
        for (var d = a.Date; d <= b.Date; d = d.AddDays(1)) list.Add(DayKey(d));
        return list;
    }

    // Conference days: start → end, as the event's local days. Hotel nights: setup day (or start) → last day.
    public static List<string> EventDays(Event e)
    {
        var list = new List<string>();
        if (e.DatesTbc) return list; // no dates yet: no days to plan, cost or tick
        var last = Tz.DayKey(e.EndDate, e.Timezone);
        for (var k = Tz.DayKey(e.StartDate, e.Timezone); string.CompareOrdinal(k, last) <= 0 && list.Count < 400; k = DayKey(FromKey(k).AddDays(1))) list.Add(k);
        return list;
    }

    public static List<string> EventNights(Event e)
    {
        var days = EventDays(e);
        // The setup day is a date-only field (saved at midday UTC): its UTC date is the day meant
        var setup = e.SetupDate is { } s && string.CompareOrdinal(DayKey(s), Tz.DayKey(e.StartDate, e.Timezone)) < 0 ? DayKey(s) : null;
        if (setup is null || days.Count == 0) return days;
        var before = Range(FromKey(setup), FromKey(days[0]));
        before.RemoveAt(before.Count - 1);
        return [.. before, .. days];
    }

    public sealed record Conflict(Session First, Session Second, string? Room, List<SessionSpeaker> Speakers);

    public static List<Conflict> AgendaConflicts(IEnumerable<Session> sessions)
    {
        static string? RoomKey(string? r) => r is null ? null : System.Text.RegularExpressions.Regex.Replace(r.Trim(), @"\s+", " ").ToLowerInvariant();
        var timed = sessions.Where(s => s.EndsAt > s.StartsAt).OrderBy(s => s.StartsAt).ToList(); // stable, like Array.sort
        var conflicts = new List<Conflict>();
        for (var i = 0; i < timed.Count; i++)
        {
            var first = timed[i];
            var ids = first.Speakers.Select(x => x.SpeakerId).ToHashSet();
            for (var j = i + 1; j < timed.Count && timed[j].StartsAt < first.EndsAt; j++)
            {
                var second = timed[j];
                var room = !string.IsNullOrEmpty(RoomKey(first.Room)) && RoomKey(first.Room) == RoomKey(second.Room) ? first.Room!.Trim() : null;
                var shared = second.Speakers.Where(x => ids.Contains(x.SpeakerId)).ToList();
                if (room is not null || shared.Count > 0) conflicts.Add(new(first, second, room, shared));
            }
        }
        return conflicts;
    }

    public static double VatOf(double total, double rate) => total * rate / (1 + rate);

    // ── People ──
    public static bool PersonActive(EventStaff p) => p.Status != AttendanceStatus.Declined;

    public static double? HotelRate(Hotel? h)
    {
        if (h is null || h.IsFree || N(h.PackagePrice) == 0 || (h.PackageNights ?? 0) == 0) return null;
        return N(h.PackagePrice) / h.PackageNights!.Value;
    }

    public sealed record PersonResult(int? Nights, int TbcNights, string? CheckIn, string? CheckOut, double? RatePerNight, double HotelCost,
        double TravelCost, bool TravelToBook, bool HasTravelLegs);

    // ── Delegates ──
    public static double? FxRate(Event e, string? currency)
    {
        if (string.IsNullOrEmpty(currency) || currency == e.Currency) return 1;
        var code = currency.ToUpperInvariant() == "EURO" ? "EUR" : currency.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(e.FxRates)) return null;
        try
        {
            using var doc = JsonDocument.Parse(e.FxRates);
            if (!doc.RootElement.TryGetProperty(code, out var v)) return null;
            var r = v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : 0;
            return r == 0 ? null : r;
        }
        catch (JsonException) { return null; }
    }
    public static bool DelegateAttending(Attendee a) => a.Payment is not (PaymentStatus.Cancelled or PaymentStatus.RecordingsOnly);
    public static bool DelegateOnDay(Attendee a, string k) => DelegateAttending(a) && Yn(Map(a.Days), k, "YES") == "YES";

    public sealed record DelegateResult(double? TotalBase, double? RevenueExclVat, bool NotConverted);

    public static DelegateResult DelegateCalc(Attendee a, Event e)
    {
        if (a.Total is null) return new(null, null, false);
        var rate = FxRate(e, a.Currency);
        if (rate is null) return new(null, null, true);
        var totalBase = N(a.Total) * rate.Value;
        return new(totalBase, totalBase / (1 + N(e.TicketVatRate)), false);
    }

    // ── Materials & stock ──
    public sealed record KitResult(int? ToOrder, string? BringOrShip);
    public static KitResult KitCalc(EventKitItem k, Event e)
    {
        int? toOrder = k.QtyHave is null ? null : Math.Max(0, k.Quantity - k.QtyHave.Value);
        var city = string.IsNullOrEmpty(e.City) ? "the event city" : e.City;
        var bring = k.CurrentlyAt switch { "EVENT_OFFICE" => $"Bring from the {city} office", "UK" => $"Ship UK → {city}", "OTHER" => "Arrange - see notes", _ => null };
        return new(toOrder, bring);
    }

    public sealed record StockResult(double TotalAtEvent, double PriceExVat, double Vat, double PriceInclVat, double EventPrice, string? Currency);
    public static StockResult StockCalc(StockLine s, Event e)
    {
        var price = N(s.Product?.ListPrice);
        var vatRate = N(e.StockVatRate ?? e.VatRate);
        var incl = price * (1 + vatRate);
        return new(s.Source == StockSource.Direct ? s.DirectQty ?? 0 : s.FromPreviousEvent + s.ShipFromWarehouse,
            price, price * vatRate, incl, incl * (1 - N(e.StockDiscount)), s.Product?.Currency);
    }

    // ── Budget ──
    private static string CostGroup(BudgetCategory c) => c switch
    {
        BudgetCategory.Venue or BudgetCategory.StandSpace => "Other venue costs",
        BudgetCategory.Accommodation => "Accommodation",
        BudgetCategory.Catering => "Catering",
        BudgetCategory.Travel => "Travel",
        BudgetCategory.PrintAndDesign or BudgetCategory.Shipping or BudgetCategory.AvAndTech or BudgetCategory.Giveaways or BudgetCategory.Marketing => "Production & materials",
        BudgetCategory.Speakers => "Speakers",
        _ => "Other",
    };
    public static readonly string[] GroupOrder = ["Delegate packages", "Team packages", "Other venue costs", "Accommodation", "Catering", "Travel", "Production & materials", "Speakers", "Other"];

    public sealed class BudgetLineResult
    {
        public string Id { get; init; } = "";
        public bool Auto { get; init; }
        public string Source { get; init; } = "";
        public string Group { get; init; } = "";
        public BudgetCategory Category { get; init; }
        public string Description { get; init; } = "";
        public double? Qty { get; init; }
        public double? UnitPrice { get; init; }
        public double Total { get; set; }
        public string? Note { get; init; }
        public SpendStatus? Status { get; init; }
        public string? Supplier { get; init; }
        public double? PaidToDate { get; init; }
        public double? Actual { get; init; }
        public double? VatRate { get; set; }
        public double Vat { get; set; }
        public double ExclVat { get; set; }
        public double? VatDeductible { get; set; }
        public double VatToReclaim { get; set; }
        public double NetCost { get; set; }
    }

    private static BudgetLineResult Money(BudgetLineResult l, Event e, decimal? lineVat = null, decimal? lineDeductible = null, double? fixedVat = null)
    {
        var rate = fixedVat ?? (lineVat is not null ? N(lineVat) : N(e.VatRate));
        var vat = VatOf(l.Total, rate);
        var deductible = lineDeductible is not null ? N(lineDeductible) : 0;
        var reclaim = e.VatReclaimOn ? vat * deductible : 0;
        l.VatRate = rate; l.Vat = vat; l.ExclVat = l.Total - vat; l.VatDeductible = deductible; l.VatToReclaim = reclaim; l.NetCost = l.Total - reclaim;
        return l;
    }

    // ── Results ──
    public sealed record TeamDay(int Yes, int Tbc, int No);
    public sealed record GroupTotal(string Group, double Total);
    public sealed record RevenueLine(string Key, string Label, int Count, double InclVat, double ExclVat, Dictionary<string, string>? Filter, string? Tab);
    public sealed record VenueCheckLine(double? Venue, double Ours, double? Diff);
    public sealed record Budget(List<BudgetLineResult> Lines, double TotalCost, List<GroupTotal> ByGroup, List<RevenueLine> Revenue, double RevenueExcl, double Result,
        int Registered, double? CostPerDelegate, double? AvgTicket, double CheckVsDetail, int NotConverted, Dictionary<string, VenueCheckLine> VenueCheck);
    public sealed record DayRow(string Day, int TeamYes, int TeamTbc, int TeamMax, int TeamNo, int Delegates, int TotalConfirmed, int? VsContract);
    public sealed record Dinner(int Yes, int Tbc, int No);
    public sealed record RoomsRow(string Label, string? HotelId, bool? Total, bool? Tbc, Dictionary<string, int> Nights);
    public sealed record PaymentRow(PaymentStatus Payment, int Count, double ExclVat);
    public sealed record Overview(int DaysToGo, int Registered, int Paid, int Pending, int Foc, int BusiestDelegates, double Contracted, double? Option,
        int BusiestTeamYes, int BusiestTeamTbc, int StandsFilled, double? StandCapacity, int SessionsNoSlides, int SessionsNoSpeaker,
        int RoomsToBook, int TbcNightGuests, int TravelToBook, int OpenTasks, int OverdueTasks,
        double TotalCost, double PaidIncl, double PendingIncl, double RevenueExcl, double Result, int InRoom, double? RoomCapacity,
        List<Dictionary<string, object>> TeamMatrix, List<DayRow> DaysTable, Dinner Dinner, List<RoomsRow> RoomsPerNight, List<PaymentRow> DelegatesByPayment);
    // filter is a small object whose shape depends on the warning ({ payment }, { day }, { sessions: [..] }, { view } ...)
    public sealed record Warning(string Text, string? Tab, Dictionary<string, object>? Filter);
    public sealed record HotelResult(double? RatePerNight);
    public sealed record Plan(List<string> Days, List<string> Nights, string? Busiest,
        Dictionary<string, PersonResult> People, Dictionary<string, DelegateResult> Delegates, Dictionary<string, HotelResult> Hotels,
        Dictionary<string, KitResult> Kit, Dictionary<string, StockResult> Stock, Budget Budget, Overview Overview, List<Warning> Warnings);

    // ── The whole plan ──
    public static Plan Compute(Event e, DateTime todayUtc)
    {
        var days = EventDays(e);
        var nights = EventNights(e);
        var people = e.Staff;
        var hotels = e.Hotels;
        var hotelsById = hotels.ToDictionary(h => h.Id);
        var active = people.Where(PersonActive).ToList();
        var delegates = e.Attendees;
        var sessions = e.Sessions;
        var kit = e.Kit;
        var exhibitors = e.Exhibitors;
        var tasks = e.Tasks;
        var nightsOf = people.ToDictionary(p => p.Id, p => Map(p.Nights));
        var daysOf = people.ToDictionary(p => p.Id, p => Map(p.Days));

        // People: nights, hotel cost, travel
        var legsByPerson = e.TravelLegs.GroupBy(l => l.PersonId).ToDictionary(g => g.Key, g => g.ToList());
        var peopleCalc = new Dictionary<string, PersonResult>();
        foreach (var p in people)
        {
            var map = nightsOf[p.Id];
            var yes = nights.Where(k => Yn(map, k) == "YES").ToList();
            var tbc = nights.Count(k => Yn(map, k) == "TBC");
            var count = p.Stay is StayType.Hotel or StayType.Apartment or StayType.GroupHouse ? yes.Count + p.ExtraNights : 0;
            var rate = HotelRate(p.HotelId is not null ? hotelsById.GetValueOrDefault(p.HotelId) : null);
            var hotelCost = PersonActive(p) && rate is > 0 && count != 0 && p.Rooms != 0 ? count * rate.Value * (p.Rooms == 0 ? 1 : p.Rooms) : 0;
            var legs = legsByPerson.GetValueOrDefault(p.Id) ?? [];
            var current = legs.Where(l => l.Status != BookingStatus.Cancelled).ToList();
            var priced = current.Where(l => l.Cost is not null).ToList();
            var needsTravel = current.Count > 0
                ? current.Any(l => l.Status is not (BookingStatus.Booked or BookingStatus.Confirmed))
                : p.TravelMode is Data.TravelMode.Flight or Data.TravelMode.Train && (legs.Count > 0 || p.TravelBooked != YesNoTbc.Yes);
            var travelCost = priced.Count > 0 ? priced.Sum(l => N(l.Cost)) : legs.Count > 0 && current.Count == 0 ? 0 : N(p.TravelCost);
            peopleCalc[p.Id] = new(count == 0 ? null : count, tbc, yes.Count > 0 ? yes[0] : null,
                yes.Count > 0 ? DayKey(FromKey(yes[^1]).AddDays(1)) : null, rate, hotelCost, travelCost, needsTravel, legs.Count > 0);
        }
        var delegateCalcs = delegates.ToDictionary(a => a.Id, a => DelegateCalc(a, e));

        var teamPerDay = days.ToDictionary(k => k, k =>
        {
            int V(string x) => active.Count(p => Yn(daysOf[p.Id], k, "TBC") == x);
            return new TeamDay(V("YES"), V("TBC"), V("NO"));
        });
        var delegatesPerDay = days.ToDictionary(k => k, k => delegates.Count(a => DelegateOnDay(a, k)));
        var contracted = N(e.DelegatePackagesContracted);

        // Budget: worked-out lines first, then the ones entered by hand
        var auto = AutoLines(e, days, people, peopleCalc, delegatesPerDay, teamPerDay, hotels, kit);
        var manual = e.BudgetLines.Select(b => Money(new BudgetLineResult
        {
            Id = b.Id, Auto = false, Source = "manual", Group = CostGroup(b.Category), Category = b.Category, Description = b.Description,
            Qty = NOrNull(b.Qty), UnitPrice = NOrNull(b.UnitPrice), Total = N(b.Planned), Status = b.Status, Supplier = b.Supplier?.Name,
            PaidToDate = NOrNull(b.PaidToDate), Actual = NOrNull(b.Actual), Note = b.Notes,
        }, e, b.VatRate, b.VatDeductible)).ToList();
        var lines = auto.Concat(manual).ToList();
        var totalCost = lines.Sum(l => l.NetCost);
        var byGroup = GroupOrder.Select(g => new GroupTotal(g, lines.Where(l => l.Group == g).Sum(l => l.NetCost))).ToList();

        // Revenue
        List<Attendee> ByPayment(PaymentStatus p) => delegates.Where(a => a.Payment == p).ToList();
        double SumBase(IEnumerable<Attendee> rows, Func<DelegateResult, double?> f) => rows.Sum(a => f(delegateCalcs[a.Id]) ?? 0);
        var paid = ByPayment(PaymentStatus.Paid);
        var pending = ByPayment(PaymentStatus.Pending);
        var foc = ByPayment(PaymentStatus.Foc);
        var sold = exhibitors.Where(x => !string.IsNullOrEmpty(x.Company) && !x.IsOwnStand).ToList();
        var exhibitorExcl = sold.Sum(x => N(x.FeeExclVat));
        var revenue = new List<RevenueLine>
        {
            new("paid", "Tickets - paid", paid.Count, SumBase(paid, d => d.TotalBase), SumBase(paid, d => d.RevenueExclVat), new() { ["payment"] = "PAID" }, null),
            new("pending", "Tickets - pending", pending.Count, SumBase(pending, d => d.TotalBase), SumBase(pending, d => d.RevenueExclVat), new() { ["payment"] = "PENDING" }, null),
            new("foc", "Free tickets (FOC)", foc.Count, 0, 0, new() { ["payment"] = "FOC" }, null),
            new("stands", "Exhibitor fees", sold.Count, exhibitorExcl * (1 + N(e.VatRate)), exhibitorExcl, null, "sales"),
        };
        var revenueExcl = revenue.Sum(r => r.ExclVat);
        var registered = paid.Count + pending.Count + foc.Count;
        var result = revenueExcl - totalCost;
        var notConverted = delegates.Count(a => delegateCalcs[a.Id].NotConverted);

        var venueLines = lines.Where(l => l.Category == BudgetCategory.Venue).Sum(l => l.Total);
        var roomLines = auto.Where(l => l.Category == BudgetCategory.Accommodation).Sum(l => l.Total);
        var venueCheck = new Dictionary<string, VenueCheckLine>
        {
            ["meetings"] = new(NOrNull(e.VenueQuoteMeetings), venueLines, e.VenueQuoteMeetings is null ? null : venueLines - N(e.VenueQuoteMeetings)),
            ["rooms"] = new(NOrNull(e.VenueQuoteRooms), roomLines, e.VenueQuoteRooms is null ? null : roomLines - N(e.VenueQuoteRooms)),
        };

        // Overview tables
        string? busiest = days.Count > 0 ? days[0] : null;
        foreach (var k in days) if (delegatesPerDay[k] > (busiest is null ? -1 : delegatesPerDay[busiest])) busiest = k;
        string[] groupCols = ["SPEAKER", "STAFF", "SALES_REP", "CLINICAL", "VIP", "OTHER"];
        string ColOf(EventStaff p) { var g = Fmt.Code(p.Group); return groupCols.Contains(g) ? g : "OTHER"; }
        Dictionary<string, object> MatrixRow(string label, List<EventStaff> rows)
        {
            var row = new Dictionary<string, object> { ["label"] = label };
            foreach (var g in groupCols) row[g] = rows.Count(p => ColOf(p) == g);
            row["total"] = rows.Count;
            return row;
        }
        var teamMatrix = new List<Dictionary<string, object>>
        {
            MatrixRow("On the list", active),
            MatrixRow("Confirmed", active.Where(p => p.Status is AttendanceStatus.Confirmed or AttendanceStatus.Attended).ToList()),
            MatrixRow("Invited", active.Where(p => p.Status == AttendanceStatus.Invited).ToList()),
            MatrixRow("Tentative", active.Where(p => p.Status == AttendanceStatus.Tentative).ToList()),
        };
        var daysTable = days.Select(k => new DayRow(k, teamPerDay[k].Yes, teamPerDay[k].Tbc, teamPerDay[k].Yes + teamPerDay[k].Tbc, teamPerDay[k].No,
            delegatesPerDay[k], teamPerDay[k].Yes + delegatesPerDay[k], contracted != 0 ? delegatesPerDay[k] - (int)contracted : null)).ToList();
        var dinner = new Dinner(active.Count(p => p.Dinner == YesNoTbc.Yes), active.Count(p => p.Dinner == YesNoTbc.Tbc), active.Count(p => p.Dinner == YesNoTbc.No));

        var sleepers = active.Where(p => p.Rooms != 0 && p.Stay is StayType.Hotel or StayType.Apartment or StayType.GroupHouse).ToList();
        int RoomsOn(IEnumerable<EventStaff> rows, string k, string v) => rows.Where(p => Yn(nightsOf[p.Id], k) == v).Sum(p => p.Rooms == 0 ? 1 : p.Rooms);
        Dictionary<string, int> PerNight(IEnumerable<EventStaff> rows, string v) => nights.ToDictionary(k => k, k => RoomsOn(rows, k, v));
        var roomsPerNight = hotels.Select(h => new RoomsRow(h.Name, h.Id, null, null, PerNight(sleepers.Where(p => p.HotelId == h.Id), "YES"))).ToList();
        roomsPerNight.Add(new("Hotel not chosen yet", null, null, null, PerNight(sleepers.Where(p => p.Stay == StayType.Hotel && p.HotelId is null), "YES")));
        roomsPerNight.Add(new("Rooms confirmed (Yes)", null, true, null, PerNight(sleepers, "YES")));
        roomsPerNight.Add(new("Still TBC", null, null, true, PerNight(sleepers, "TBC")));

        var delegatesByPayment = new[] { PaymentStatus.Paid, PaymentStatus.Pending, PaymentStatus.Foc, PaymentStatus.Cancelled, PaymentStatus.RecordingsOnly }
            .Select(p => { var rows = ByPayment(p); return new PaymentRow(p, rows.Count, SumBase(rows, d => d.RevenueExclVat)); }).ToList();

        // Counts behind the "at a glance" numbers and warnings
        var realSessions = sessions.Where(s => SessionTypes.Contains(s.Type)).ToList();
        var noSlides = realSessions.Where(s => !s.SlidesReceived).ToList();
        var noSpeaker = realSessions.Where(s => s.Speakers.Count == 0).ToList();
        var hotelGuests = active.Where(p => p.Stay == StayType.Hotel && p.Rooms != 0).ToList();
        var roomsToBook = hotelGuests.Where(p => p.HotelBooked != YesNoTbc.Yes).ToList();
        var tbcNightGuests = hotelGuests.Where(p => peopleCalc[p.Id].TbcNights > 0).ToList();
        var travelToBook = active.Where(p => peopleCalc[p.Id].TravelToBook).ToList();
        var todayStart = todayUtc.Date;
        var openTasks = tasks.Where(t => t.Status != TaskStatus.Done).ToList();
        var overdue = openTasks.Where(t => t.DueDate is not null && t.DueDate < todayStart).ToList();
        var daysToGo = (int)Math.Round((e.StartDate.Date - todayStart).TotalDays, MidpointRounding.AwayFromZero);
        var teamYesMax = Math.Max(0, days.Count == 0 ? 0 : days.Max(k => teamPerDay[k].Yes));
        var standsFilled = exhibitors.Count(x => !string.IsNullOrEmpty(x.Company));

        var warnings = new List<Warning>();
        void Warn(string text, string? tab, Dictionary<string, object>? filter) => warnings.Add(new(text, tab, filter));
        if (pending.Count > 0) Warn($"{pending.Count} delegate payment{(pending.Count > 1 ? "s are" : " is")} still pending", "attendees", new() { ["payment"] = "PENDING" });
        foreach (var k in days.Where(k => contracted != 0 && delegatesPerDay[k] > contracted))
            Warn($"{FromKey(k).ToString("dddd", GB)}: {delegatesPerDay[k] - contracted} delegates above the contract - check with the venue", "attendees", new() { ["day"] = k });
        if (e.StaffPackagesBooked is not null && teamYesMax > e.StaffPackagesBooked)
            Warn($"{teamYesMax - e.StaffPackagesBooked} more team marked Yes than packages booked - update the venue", "staff", new() { ["day"] = "busiest" });
        foreach (var c in AgendaConflicts(sessions))
        {
            var shared = string.Join(", ", new[] { c.Room }.Concat(c.Speakers.Select(x => x.Speaker?.Name ?? "Shared speaker")).Where(s => !string.IsNullOrEmpty(s)));
            Warn($"Agenda clash: {c.First.Title} and {c.Second.Title} overlap ({shared})", "agenda", new() { ["sessions"] = new[] { c.First.Id, c.Second.Id } });
        }
        if (noSlides.Count > 0) Warn($"{noSlides.Count} session{(noSlides.Count > 1 ? "s" : "")} without slides", "agenda", new() { ["slides"] = "missing" });
        if (noSpeaker.Count > 0) Warn($"{noSpeaker.Count} session{(noSpeaker.Count > 1 ? "s have" : " has")} no speaker yet", "agenda", new() { ["speaker"] = "none" });
        if (tbcNightGuests.Count > 0) Warn($"{tbcNightGuests.Count} hotel guest{(tbcNightGuests.Count > 1 ? "s have" : " has")} TBC nights", "staff", new() { ["view"] = "tbc-nights" });
        if (roomsToBook.Count > 0) Warn($"{roomsToBook.Count} hotel room{(roomsToBook.Count > 1 ? "s" : "")} not booked yet", "staff", new() { ["view"] = "rooms-to-book" });
        if (travelToBook.Count > 0) Warn($"{travelToBook.Count} {(travelToBook.Count == 1 ? "person needs" : "people need")} travel booked", "staff", new() { ["view"] = "travel-to-book" });
        if (overdue.Count > 0) Warn($"{overdue.Count} overdue task{(overdue.Count > 1 ? "s" : "")}", "tasks", new() { ["view"] = "overdue" });
        if (notConverted > 0) Warn($"{notConverted} ticket{(notConverted > 1 ? "s" : "")} in a currency without an exchange rate - add the rate in settings", "attendees", new() { ["view"] = "not-converted" });
        foreach (var (k, c) in venueCheck)
            if (c.Diff is { } d && Math.Abs(d) >= 1)
                Warn($"Venue {k} total differs from the budget by {Math.Round(Math.Abs(d), MidpointRounding.AwayFromZero).ToString("N0", GB)} {e.Currency}", "budget", null);
        if (result < 0 && (revenueExcl != 0 || totalCost != 0)) Warn("The event makes a loss on current numbers", "budget", null);

        var busiestYes = busiest is null ? 0 : teamPerDay[busiest].Yes;
        return new Plan(days, nights, busiest, peopleCalc, delegateCalcs,
            hotels.ToDictionary(h => h.Id, h => new HotelResult(HotelRate(h))),
            kit.ToDictionary(k => k.Id, k => KitCalc(k, e)),
            e.StockLines.ToDictionary(s => s.Id, s => StockCalc(s, e)),
            new Budget(lines, totalCost, byGroup, revenue, revenueExcl, result, registered,
                registered > 0 ? totalCost / registered : null,
                paid.Count > 0 ? revenue[0].ExclVat / paid.Count : null,
                byGroup.Sum(g => g.Total) - totalCost, notConverted, venueCheck),
            new Overview(daysToGo, registered, paid.Count, pending.Count, foc.Count, busiest is null ? 0 : delegatesPerDay[busiest], contracted, NOrNull(e.DelegatePackagesOption),
                busiestYes, busiest is null ? 0 : teamPerDay[busiest].Tbc, standsFilled, NOrNull(e.StandCapacity),
                noSlides.Count, noSpeaker.Count, roomsToBook.Count, tbcNightGuests.Count, travelToBook.Count, openTasks.Count, overdue.Count,
                totalCost, revenue[0].InclVat, revenue[1].InclVat, revenueExcl, result,
                busiest is null ? 0 : busiestYes + delegatesPerDay[busiest], NOrNull(e.RoomCapacity),
                teamMatrix, daysTable, dinner, roomsPerNight, delegatesByPayment),
            warnings);
    }

    private static List<BudgetLineResult> AutoLines(Event e, List<string> days, List<EventStaff> people, Dictionary<string, PersonResult> peopleCalc,
        Dictionary<string, int> delegatesPerDay, Dictionary<string, TeamDay> teamPerDay, List<Hotel> hotels, List<EventKitItem> kit)
    {
        var lines = new List<BudgetLineResult>();
        void Add(string key, string group, BudgetCategory category, string description, double? qty, double? unitPrice, double total, string note, double? vat = null)
        {
            var l = new BudgetLineResult { Id = $"auto:{key}", Auto = true, Source = key, Group = group, Category = category, Description = description, Qty = qty, UnitPrice = unitPrice, Total = total, Note = note };
            lines.Add(Money(l, e, fixedVat: vat));
        }
        string DayName(string k) => FromKey(k).ToString("ddd d MMM", GB);
        var contracted = N(e.DelegatePackagesContracted);
        var rate = N(e.DelegatePackageRate);
        if (rate != 0)
        {
            if (contracted != 0)
                foreach (var k in days) Add($"delegate-day-{k}", "Delegate packages", BudgetCategory.Venue, $"Delegate day packages - {DayName(k)}", contracted, rate, contracted * rate, "Contracted with the venue");
            var above = days.Sum(k => Math.Max(0, delegatesPerDay[k] - contracted));
            Add("delegate-above", "Delegate packages", BudgetCategory.Venue, "Delegate packages above contract (forecast)", above, rate, above * rate, "Delegates attending above the contracted number");
        }
        var staffRate = N(e.StaffPackageRate) is var sr && sr != 0 ? sr : rate;
        if (staffRate != 0)
        {
            var booked = N(e.StaffPackagesBooked);
            var qty = days.Sum(k => Math.Max(booked, teamPerDay[k].Yes));
            Add("team-packages", "Team packages", BudgetCategory.Venue, "Team & speaker day packages", qty, staffRate, qty * staffRate, $"Booked {booked.ToString(CultureInfo.InvariantCulture)}/day, or team marked Yes if more");
        }
        foreach (var h in hotels)
        {
            if (HotelRate(h) is not { } hr) continue;
            var guests = people.Where(p => p.HotelId == h.Id && PersonActive(p) && p.Rooms != 0).ToList();
            var nights = guests.Sum(p => (peopleCalc[p.Id].Nights ?? 0) * (p.Rooms == 0 ? 1 : p.Rooms));
            var total = guests.Sum(p => peopleCalc[p.Id].HotelCost);
            Add($"rooms-{h.Id}", "Accommodation", BudgetCategory.Accommodation, $"Rooms - {h.Name}", nights, hr, total, "Room nights marked Yes on the guest list");
        }
        var travellers = people.Where(p => PersonActive(p) && peopleCalc[p.Id].TravelCost > 0).ToList();
        Add("travel", "Travel", BudgetCategory.Travel, "Flights, trains & road travel", travellers.Count, null, travellers.Sum(p => peopleCalc[p.Id].TravelCost), "From travel bookings or the traveller’s estimate", vat: 0);
        var costed = kit.Where(k => N(k.Cost) > 0 && k.Status != KitStatus.NotNeeded).ToList();
        var gifts = costed.Where(k => k.Group == "Speaker gifts").ToList();
        var materials = costed.Where(k => k.Group != "Speaker gifts").ToList();
        Add("materials", "Production & materials", BudgetCategory.PrintAndDesign, "Event materials", materials.Count, null, materials.Sum(k => N(k.Cost)), "From Kit & boxes");
        var paidSpeakers = people.Where(p => PersonActive(p) && N(p.Fee) > 0).ToList();
        Add("speaker-fees", "Speakers", BudgetCategory.Speakers, "Speaker fees", paidSpeakers.Count, null, paidSpeakers.Sum(p => N(p.Fee)), "From the guest list", vat: 0);
        Add("speaker-gifts", "Speakers", BudgetCategory.Giveaways, "Speaker gifts", gifts.Count, null, gifts.Sum(k => N(k.Cost)), "Kit & boxes → Speaker gifts");
        if (e.DinnerFoodTotal is not null) Add("dinner-food", "Catering", BudgetCategory.Catering, "VIP dinner - food", 1, null, N(e.DinnerFoodTotal), "From event settings");
        if (e.DinnerDrinksTotal is not null) Add("dinner-drinks", "Catering", BudgetCategory.Catering, "VIP dinner - drinks", 1, null, N(e.DinnerDrinksTotal), "From event settings");
        return lines;
    }
}
