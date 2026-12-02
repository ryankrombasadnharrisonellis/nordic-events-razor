using Microsoft.AspNetCore.Mvc.RazorPages;
using NordicEvents.Web.Data;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Lib;

// Base for every logged-in page: the current user and the database
public abstract class AppPage(AppDb db) : PageModel
{
    protected AppDb Db { get; } = db;
    public CurrentUser Me => _me ??= CurrentUser.From(User);
    private CurrentUser? _me;

    // A short green message on the next page (after a redirect)
    protected void Flash(string message) => TempData["Flash"] = message;

    // Start of today in UTC: a task due today isn't overdue until tomorrow (same rule as the Node app)
    public static DateTime TodayUtc => DateTime.UtcNow.Date;
}

public static class EventView
{
    public static Brand? LeadBrand(Event e) => (e.Brands.FirstOrDefault(b => b.IsLead) ?? e.Brands.FirstOrDefault())?.Brand;
    // dnalife-led events switch the accent to dnalife blue
    public static string Theme(Event e) => LeadBrand(e)?.ShortCode == "DNA" ? "dnalife" : "nordic";
    public static string Where(Event e) => e.IsVirtual ? "Online"
        : string.Join(", ", new[] { e.Venue?.Name, e.City, e.Country }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()) is { Length: > 0 } w ? w
        : e.VenueId is null ? "Venue to be decided" : "";
    // The event's accent colour (a #hex from the database), else the brand tint token
    public static string Accent(Event e) => e.CoverColour is not null && System.Text.RegularExpressions.Regex.IsMatch(e.CoverColour, "^#[0-9a-fA-F]{3,8}$") ? e.CoverColour : "var(--tint-50)";
}
