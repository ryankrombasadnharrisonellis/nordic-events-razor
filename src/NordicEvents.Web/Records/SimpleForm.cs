using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Records;

// Forms for records that don't belong to one event (speakers, suppliers, venues, catalogue items): the same field types
// and parsing as the record forms, with a few checks the Node app makes on these (emails, websites, ratings).
public static class SimpleForm
{
    private static readonly Event NoEvent = new();
    public static readonly Opt[] Ratings = [new("5", "★★★★★ Excellent"), new("4", "★★★★ Good"), new("3", "★★★ OK"), new("2", "★★ Poor"), new("1", "★ Avoid")];

    public static (Dictionary<string, object?> Data, Dictionary<string, string> Errors) Parse(IEnumerable<Field> fields, IFormCollection form)
    {
        var data = new Dictionary<string, object?>();
        var errors = new Dictionary<string, string>();
        foreach (var f in fields.Where(f => f.IsInput && !f.Local))
        {
            try
            {
                if (f.Name is "lat" or "lng")
                {
                    // Coordinates can be negative (west / south): latitude within ±90, longitude within ±180
                    var raw = form[f.Name].FirstOrDefault()?.Trim();
                    var max = f.Name == "lat" ? 90 : 180;
                    data[f.Name] = string.IsNullOrEmpty(raw) ? null
                        : double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var c) && double.IsFinite(c) && Math.Abs(c) <= max
                            ? c : throw new UserError($"{f.Label} is not valid");
                    continue;
                }
                var v = RecordService.ParseValue(f, form[f.Name].Select(x => x ?? "").ToArray(), NoEvent);
                if (f.Required && v is null) throw new UserError($"{f.Label} is needed");
                if (v is string str && f.Name.Contains("email", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Kinds.Email.IsMatch(str)) throw new UserError("That email address doesn't look right");
                    v = str.ToLowerInvariant();
                }
                if (v is string web && f.Name == "website")
                {
                    var url = Regex.IsMatch(web, "^https?://", RegexOptions.IgnoreCase) ? web : $"https://{web}";
                    v = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Contains('.') ? u.ToString() : throw new UserError("That website doesn't look right");
                }
                if (f.Name == "rating" && v is int r && r is < 1 or > 5) throw new UserError("Rating is 1 to 5 stars");
                data[f.Name] = v;
            }
            catch (UserError e) { errors[f.Name] = e.Message; }
        }
        return (data, errors);
    }

    public static Dictionary<string, string[]> Values(IEnumerable<Field> fields, object? row) =>
        fields.Where(f => f.IsInput).ToDictionary(f => f.Name, f => row is null ? [] : RecordService.FormValue(f, RecordService.Get(row, f), NoEvent));

    public static Dictionary<string, string[]> Posted(IEnumerable<Field> fields, IFormCollection form) =>
        fields.Where(f => f.IsInput).ToDictionary(f => f.Name, f => form[f.Name].Select(x => x ?? "").ToArray());

    // Did saving change anything (compared as stored)?
    public static bool Changed(object row, IReadOnlyDictionary<string, object?> before) =>
        RecordService.Snapshot(row).Any(kv => kv.Key != "updatedAt" && !Equals(kv.Value, before.GetValueOrDefault(kv.Key)));

    // A link from the database is used only when it's a web address
    public static string? WebLink(string? url) => url is not null && (url.StartsWith("https://") || url.StartsWith("http://")) ? url : null;
    public static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : url;
}
