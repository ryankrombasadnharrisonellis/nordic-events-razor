using System.Globalization;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Lib;

// Formatting shared by every page (the Node app's client/src/lib/format.js). Dates are en-GB.
public static class Fmt
{
    private static readonly CultureInfo GB = CultureInfo.GetCultureInfo("en-GB");

    // PostEvent / "POST_EVENT" → "Post event"
    public static string Label(object? value)
    {
        if (value is null) return "";
        var s = value is Enum e ? new UpperSnakeNameTranslator().TranslateMemberName(e.ToString()) : value.ToString() ?? "";
        if (s == "TODO") return "To do"; // a task's status reads as two words
        s = s.Replace('_', ' ').ToLowerInvariant();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    // The database spelling of an enum value ("POST_EVENT"), e.g. for badge colours and query strings
    public static string Code(Enum e) => new UpperSnakeNameTranslator().TranslateMemberName(e.ToString());

    // An undated event's placeholder day (Event.DatesTbcDay) never shows as a date
    public static string Date(DateTime? d, string format = "d MMM yyyy") => d is null ? "-" : Event.IsTbcDay(d.Value) ? "Dates TBC" : d.Value.ToString(format, GB);
    public static string DayMonth(DateTime? d) => Date(d, "d MMM");
    // "Staff", "Staff and Food", "Staff, Food and Agenda & speakers"
    public static string List(IEnumerable<string> items)
    {
        var l = items.ToList();
        return l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
    }

    public const string DatesTbc = "Dates to be decided";
    public static string Range(DateTime start, DateTime end) =>
        Event.IsTbcDay(start) ? DatesTbc
        : start.Date == end.Date ? Date(start) : $"{DayMonth(start)} – {Date(end)}";

    // Same output as the Node app's Intl.NumberFormat('en-GB', { style: 'currency' }): £48,000 · €120 · DKK 750
    public static string Money(decimal? v, string currency = "GBP", int digits = 0)
    {
        if (v is null) return "-";
        var n = Math.Abs(v.Value).ToString(digits > 0 ? $"N{digits}" : "N0", GB);
        var sign = v.Value < 0 ? "-" : "";
        return currency switch { "GBP" => $"{sign}£{n}", "EUR" => $"{sign}€{n}", "USD" => $"{sign}US${n}", _ => $"{sign}{currency}\u00a0{n}" };
    }

    public static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    // Status badge colours (same table as the Node app's ui.jsx)
    // Badge colours: the Node app's TONES (client/src/components/ui.jsx)
    private static readonly Dictionary<string, string> Tones = new()
    {
        ["DONE"] = "green", ["CONFIRMED"] = "green", ["BOOKED"] = "green", ["PAID"] = "green", ["CHECKED_IN"] = "green", ["DELIVERED"] = "green", ["IN_STORAGE"] = "green", ["ATTENDED"] = "green",
        ["SYNCED_TO_VMS"] = "green", ["MATCHED"] = "green", ["RETURNED"] = "green", ["FIRST_ORDER"] = "green", ["CLOSED"] = "grey", ["IN_PROGRESS"] = "blue", ["IN_DESIGN"] = "blue", ["IN_REVIEW"] = "blue",
        ["MAKING_EDITS"] = "amber", ["NOT_NOW"] = "grey", ["PACKED"] = "blue", ["PLANNING"] = "blue", ["IN_TRANSIT"] = "blue", ["SHIPPED"] = "blue", ["REQUESTED"] = "blue", ["RESERVED"] = "blue",
        ["LIVE"] = "blue", ["INVITED"] = "blue", ["CONTACTED"] = "blue", ["MEETING_BOOKED"] = "blue", ["AT_EVENT"] = "blue", ["AT_VENUE"] = "blue", ["QUOTED"] = "blue", ["APPROVED"] = "blue",
        ["ORDERED"] = "blue", ["INVOICED"] = "blue", ["REGISTERED"] = "blue", ["PAYMENT_LINK_SENT"] = "blue", ["TODO"] = "grey", ["IDEA"] = "grey", ["ESTIMATE"] = "grey", ["TO_BOOK"] = "amber",
        ["TENTATIVE"] = "amber", ["RETURNING"] = "amber", ["POST_EVENT"] = "amber", ["WAITLISTED"] = "amber", ["NEW"] = "amber", ["NEEDS_REVIEW"] = "amber", ["NOT_SYNCED"] = "amber", ["PLANNED"] = "amber",
        ["IN_REPAIR"] = "amber", ["CONSUMED"] = "grey", ["YES"] = "green", ["NO"] = "grey", ["TBC"] = "amber", ["PENDING"] = "red", ["FOC"] = "blue", ["RECORDINGS_ONLY"] = "grey",
        ["TO_ORDER"] = "amber", ["NOT_NEEDED"] = "grey", ["IN_HOUSE"] = "grey", ["TO_CONFIRM"] = "amber", ["BLOCKED"] = "red", ["OVERDUE"] = "red", ["CANCELLED"] = "red", ["LOST"] = "red",
        ["NO_SHOW"] = "red", ["FAILED_SYNC"] = "red", ["CUSTOMS_HOLD"] = "red", ["DELAYED"] = "red", ["MISSING"] = "red", ["URGENT"] = "red", ["HIGH"] = "amber", ["DECLINED"] = "red",
        ["NOT_INTERESTED"] = "grey",
    };
    public static string Tone(Enum e) => Tones.GetValueOrDefault(Code(e), "grey");
    public static string Tone(string code) => Tones.GetValueOrDefault(code, "grey");
}

// Event time zones: times are stored in UTC and shown in the event's own zone (Event.Timezone, an IANA name),
// daylight saving included. .NET reads IANA names on every platform.
public static class Tz
{
    public static TimeZoneInfo Zone(string? id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id ?? "UTC"); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    public static bool Known(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        try { TimeZoneInfo.FindSystemTimeZoneById(id); return true; }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return false; }
    }

    public static DateTime Local(DateTime utc, string? zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone(zone));

    public static string Time(DateTime? utc, string? zone) => utc is null ? "" : Local(utc.Value, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
    public static string DayKey(DateTime utc, string? zone) => Local(utc, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Today(string? zone) => DayKey(DateTime.UtcNow, zone);

    // "2027-01-15T09:00" at the venue → UTC. Clock-change days: a skipped time moves forward an hour,
    // a repeated time takes the first (summer-time) instant - same as the Node app's zonedInstant.
    public static DateTime ToUtc(DateTime local, string? zone)
    {
        var tz = Zone(zone);
        var clock = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(clock)) clock = clock.AddHours(1);
        if (tz.IsAmbiguousTime(clock))
        {
            var offsets = tz.GetAmbiguousTimeOffsets(clock);
            return DateTime.SpecifyKind(clock - offsets.Max(), DateTimeKind.Utc);
        }
        return TimeZoneInfo.ConvertTimeToUtc(clock, tz);
    }

    // "Copenhagen" from "Europe/Copenhagen"
    public static string City(string? zone) => string.IsNullOrEmpty(zone) ? "UTC" : zone.Split('/')[^1].Replace('_', ' ');
}
