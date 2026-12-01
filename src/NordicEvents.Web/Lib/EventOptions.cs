using System.Text.RegularExpressions;

namespace NordicEvents.Web.Lib;

// Choices on the event form - the same lists as the Node app's client/src/lib/events.js
public static class EventOptions
{
    // Countries we run events in → default time zone and currency (both can still be changed)
    public static readonly Dictionary<string, (string Zone, string Currency)> Countries = new()
    {
        ["United Kingdom"] = ("Europe/London", "GBP"), ["Ireland"] = ("Europe/Dublin", "EUR"), ["Denmark"] = ("Europe/Copenhagen", "DKK"),
        ["Sweden"] = ("Europe/Stockholm", "SEK"), ["Norway"] = ("Europe/Oslo", "NOK"), ["Finland"] = ("Europe/Helsinki", "EUR"),
        ["Netherlands"] = ("Europe/Amsterdam", "EUR"), ["Belgium"] = ("Europe/Brussels", "EUR"), ["Germany"] = ("Europe/Berlin", "EUR"),
        ["France"] = ("Europe/Paris", "EUR"), ["Spain"] = ("Europe/Madrid", "EUR"), ["Italy"] = ("Europe/Rome", "EUR"),
        ["Switzerland"] = ("Europe/Zurich", "CHF"), ["Austria"] = ("Europe/Vienna", "EUR"), ["Poland"] = ("Europe/Warsaw", "PLN"),
        ["United Arab Emirates"] = ("Asia/Dubai", "AED"), ["United States"] = ("America/New_York", "USD"),
    };
    public static readonly string[] Timezones = Countries.Values.Select(v => v.Zone).Distinct().Order().ToArray();
    public static readonly string[] Currencies = ["GBP", "EUR", "DKK", "SEK", "NOK", "CHF", "PLN", "AED", "USD"];

    // Event card accent colours = the "Events 2026" brand tokens. The event stores the hex, read from brand-tokens.css
    // so the colours are never typed twice.
    public static readonly (string Token, string Name)[] AccentTokens =
        [("--event-dubai-yellow", "Yellow"), ("--event-amsterdam-green", "Mint"), ("--event-frankfurt-green", "Olive"), ("--event-copenhagen-pink", "Pink")];

    private static List<(string Token, string Name, string Hex)>? _accents;
    public static List<(string Token, string Name, string Hex)> Accents(string webRoot)
    {
        if (_accents is not null) return _accents;
        var css = File.Exists(Path.Combine(webRoot, "css", "brand-tokens.css")) ? File.ReadAllText(Path.Combine(webRoot, "css", "brand-tokens.css")) : "";
        _accents = AccentTokens.Select(a => (a.Token, a.Name, Regex.Match(css, Regex.Escape(a.Token) + @"\s*:\s*(#[0-9a-fA-F]{6})").Groups[1].Value.ToLowerInvariant()))
            .Where(a => a.Item3.Length == 7).ToList();
        return _accents;
    }
}
