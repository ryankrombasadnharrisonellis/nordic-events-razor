using System.Globalization;
using System.Text.RegularExpressions;

namespace NordicEvents.Web.Services.Guides;

// A colour for each section (tab) of a guide. Stored in the guide's text as #hex per tab; a section without one keeps
// the guide's Nordic Blue. On the page a colour sets that section's headings, fills and tints (guide.css variables).
// Headings and white-on-colour fills always stay readable: a light colour (yellow, pale pink) is deepened for them
// until it reaches 4.5:1 against white, while the soft tints keep the colour as picked.
public static class GuideColours
{
    // Tab ids of the guide page (_GuidePage) that can take a colour
    public static readonly string[] Sections = ["overview", "setup", "programme", "speakers", "roles", "travel", "practical", "resources", "contacts"];

    // The swatches offered in the editor: the Nordic Group palette (brand-tokens.css) - anything else via "Custom"
    public static readonly (string Hex, string Name)[] Swatches =
    [
        ("#00769f", "Nordic Blue"), ("#0097c8", "dnalife blue"), ("#00499a", "Dark blue"), ("#00aca8", "Turquoise"),
        ("#21994d", "Green"), ("#70286a", "Purple"), ("#a64767", "Smoothie purple"), ("#d7215b", "Pink"),
        ("#ae0f0a", "Red"), ("#ee7330", "Orange"), ("#f07d80", "Copenhagen pink"), ("#fad860", "Dubai yellow"),
    ];

    private static readonly Regex Hex = new("^#[0-9a-fA-F]{6}$");

    public static string? Valid(string? s) => s?.Trim() is { } t && Hex.IsMatch(t) ? t.ToLowerInvariant() : null;

    // Only known sections and real #hex colours are kept
    public static Dictionary<string, string> Clean(IDictionary<string, string>? colours)
    {
        var clean = new Dictionary<string, string>();
        if (colours is null) return clean;
        foreach (var (key, value) in colours)
            if (Sections.Contains(key) && Valid(value) is { } hex) clean[key] = hex;
        return clean;
    }

    // The CSS variables for one section, or null to keep the guide's own colours
    public static string? Style(string? colour)
    {
        if (Valid(colour) is not { } hex) return null;
        var c = Rgb(hex);
        var text = c;
        for (var i = 0; i < 20 && Contrast(text, (255, 255, 255)) < 4.5; i++) text = Mix(text, (0, 0, 0), 0.1);
        string Tint(double share) => Css(Mix(c, (255, 255, 255), 1 - share));
        return $"--headline:{Css(text)};--on-brand:#ffffff;--tint-10:{Tint(.10)};--tint-25:{Tint(.25)};--tint-40:{Tint(.40)};--tint-60:{Tint(.60)}";
    }

    private static (double R, double G, double B) Rgb(string hex) =>
        (int.Parse(hex[1..3], NumberStyles.HexNumber), int.Parse(hex[3..5], NumberStyles.HexNumber), int.Parse(hex[5..7], NumberStyles.HexNumber));

    // `share` of `b` mixed into `a`
    private static (double, double, double) Mix((double R, double G, double B) a, (double R, double G, double B) b, double share) =>
        (a.R + (b.R - a.R) * share, a.G + (b.G - a.G) * share, a.B + (b.B - a.B) * share);

    private static string Css((double R, double G, double B) c) =>
        $"#{(int)Math.Round(c.R):x2}{(int)Math.Round(c.G):x2}{(int)Math.Round(c.B):x2}";

    // WCAG contrast ratio
    private static double Contrast((double R, double G, double B) a, (double R, double G, double B) b)
    {
        static double L((double R, double G, double B) c)
        {
            static double Ch(double v) { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        var (x, y) = (L(a), L(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
