using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Guides;

namespace NordicEvents.Web.Pages.Events;

// The event's delegate guide and staff handbook: their secret links, on / off, preview and edit.
// Anyone who sees the agenda can look; admins, event managers and the event's owner change them.
public class GuidesModel(AppDb db, GuideService guides) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public Event Event { get; private set; } = null!;
    public Dictionary<string, EventGuide> Guides { get; private set; } = [];
    public Dictionary<string, string> Editors { get; private set; } = [];
    public bool CanEdit { get; private set; }
    public GuideFacts Facts { get; private set; } = null!;
    // The words the two guides use, each with what is behind it now (filled in from the venue, settings or agenda)
    public List<GuideFacts.Word> Used { get; private set; } = [];
    // The event tab the guides were opened from (?from=agenda), remembered for this event while the guides are open,
    // so "Back" returns there even after a preview, an edit or a link change.
    [BindProperty(SupportsGet = true)] public string? From { get; set; }
    public string BackUrl { get; private set; } = "";
    public string BackLabel { get; private set; } = "← Back to the event";

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!rights.Sees("agenda")) return StatusCode(StatusCodes.Status403Forbidden);
        CanEdit = rights.Full && Access.CanEdit(Me.Role);
        Guides = await guides.EnsureAsync(e);
        Facts = await guides.FactsAsync(e.Id);
        var text = string.Join("\n", Guides.Values.SelectMany(g => GuideContent.Parse(g.Content).Texts()));
        Used = Facts.UsedIn(text);
        var cookie = $"guides-from-{e.Id}";
        var tab = DetailModel.AllTabs.FirstOrDefault(t => t.Key == (From ?? Request.Cookies[cookie]));
        if (From is not null) Response.Cookies.Append(cookie, tab.Key ?? "", new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = Request.IsHttps, Path = $"/events/{e.Id}" });
        if (tab.Key is not null and not "overview") { BackUrl = $"/events/{e.Id}?tab={tab.Key}"; BackLabel = $"← {tab.Label}"; }
        else BackUrl = $"/events/{e.Id}";
        var editorIds = Guides.Values.Select(g => g.UpdatedById).OfType<string>().Distinct().ToList();
        Editors = await Db.Users.AsNoTracking().Where(u => editorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name);
        return null;
    }

    public string Link(EventGuide g) => $"{Request.Scheme}://{Request.Host}/guide/{g.Token}";

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ?? Page();

    private async Task<(IActionResult? Stop, EventGuide? Guide)> ForChangeAsync(string kind)
    {
        if (await LoadAsync() is { } stop) return (stop, null);
        if (!CanEdit) return (StatusCode(StatusCodes.Status403Forbidden), null);
        var k = GuideKinds.FromSlug(kind);
        if (k is null) return (NotFound(), null);
        var g = await Db.EventGuides.FirstAsync(x => x.EventId == Event.Id && x.Kind == k);
        return (null, g);
    }

    private IActionResult Back(EventGuide g) => Redirect($"/events/{Event.Id}/guides#{GuideKinds.Slug(g.Kind)}");

    public async Task<IActionResult> OnPostLinkAsync(string kind, bool on)
    {
        var (stop, g) = await ForChangeAsync(kind);
        if (stop is not null) return stop;
        await guides.SetEnabledAsync(g!, on, Me);
        Flash(on ? $"The {GuideKinds.Name(g!.Kind).ToLowerInvariant()} link is on. Anyone with the link can open it." : $"The {GuideKinds.Name(g!.Kind).ToLowerInvariant()} link is off. The link shows \"not found\" until you turn it on again.");
        return Back(g);
    }

    public async Task<IActionResult> OnPostNewLinkAsync(string kind)
    {
        var (stop, g) = await ForChangeAsync(kind);
        if (stop is not null) return stop;
        await guides.NewLinkAsync(g!, Me);
        Flash("New link made. The old link no longer works, so send people the new one.");
        return Back(g!);
    }

    public async Task<IActionResult> OnPostResetAsync(string kind)
    {
        var (stop, g) = await ForChangeAsync(kind);
        if (stop is not null) return stop;
        await guides.ResetAsync(g!, Me);
        Flash($"The {GuideKinds.Name(g!.Kind).ToLowerInvariant()} is back to the standard text.");
        return Back(g!);
    }
}
