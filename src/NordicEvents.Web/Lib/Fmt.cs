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
        s = s.Replace('_', ' ').ToLowerInvariant();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    // The database spelling of an enum value ("POST_EVENT"), e.g. for badge colours and query strings
    public static string Code(Enum e) => new UpperSnakeNameTranslator().TranslateMemberName(e.ToString());

    public static string Date(DateTime? d, string format = "d MMM yyyy") => d is null ? "-" : d.Value.ToString(format, GB);
    public static string DayMonth(DateTime? d) => Date(d, "d MMM");

    public static string Range(DateTime start, DateTime end) =>
        start.Date == end.Date ? Date(start) : $"{DayMonth(start)} – {Date(end)}";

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
    private static readonly Dictionary<string, string> Tones = new()
    {
        ["DONE"] = "green", ["CONFIRMED"] = "green", ["BOOKED"] = "green", ["PAID"] = "green", ["CHECKED_IN"] = "green", ["ATTENDED"] = "green", ["CLOSED"] = "grey",
        ["IN_PROGRESS"] = "blue", ["PLANNING"] = "blue", ["LIVE"] = "blue", ["INVITED"] = "blue", ["REGISTERED"] = "blue", ["FOC"] = "blue",
        ["TODO"] = "grey", ["IDEA"] = "grey", ["POST_EVENT"] = "amber", ["WAITLISTED"] = "amber", ["TENTATIVE"] = "amber",
        ["YES"] = "green", ["NO"] = "grey", ["TBC"] = "amber", ["PENDING"] = "red", ["RECORDINGS_ONLY"] = "grey",
        ["BLOCKED"] = "red", ["CANCELLED"] = "red", ["NO_SHOW"] = "red", ["DECLINED"] = "red", ["URGENT"] = "red", ["HIGH"] = "amber",
        ["LOW"] = "grey", ["MEDIUM"] = "grey",
    };
    public static string Tone(Enum e) => Tones.GetValueOrDefault(Code(e), "grey");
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
