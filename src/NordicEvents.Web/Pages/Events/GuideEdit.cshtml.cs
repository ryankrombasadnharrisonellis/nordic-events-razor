using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Pages.Guide;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Guides;

namespace NordicEvents.Web.Pages.Events;

// Edit the written parts of a guide. Rows left empty are dropped on save; two empty rows are always offered to add more.
// If someone else saved since this page was opened, nothing is saved and the person is told (their text stays on screen).
public class GuideEditModel(AppDb db, GuideService guides) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Kind { get; set; } = "";
    [BindProperty] public GuideContent Input { get; set; } = new();
    [BindProperty] public string? FromAirportText { get; set; }
    [BindProperty] public string? GoingHomeText { get; set; }
    [BindProperty] public long Stamp { get; set; }
    // Where the person came from on the preview (its tab), and the editor step they were on when they saved
    [BindProperty(SupportsGet = true)] public string? Back { get; set; }
    [BindProperty] public string? At { get; set; }

    // Editor step → the preview tab that shows it
    private static readonly Dictionary<string, string> StepTab = new()
    {
        ["overview"] = "overview", ["setup"] = "setup", ["days"] = "programme", ["roles"] = "roles",
        ["travel"] = "travel", ["practical"] = "practical", ["downloads"] = "resources", ["contacts"] = "contacts",
    };
    private static readonly HashSet<string> PreviewTabs = [.. StepTab.Values, "speakers"];
    public string? BackTab => Back is not null && PreviewTabs.Contains(Back) ? Back : null;
    public string PreviewUrl(string? tab = null) => $"/events/{Id}/guides/{GuideKinds.Slug(GuideKind)}/preview" + ((tab ?? BackTab) is { } t ? $"#{t}" : "");

    public Event Event { get; private set; } = null!;
    public string GuideKind { get; private set; } = GuideKinds.Delegate;
    public bool Staff => GuideKind == GuideKinds.Staff;
    public List<GuideBuilder.ProgrammeDay> Days { get; private set; } = [];
    public List<Document> Documents { get; private set; } = [];
    public string? Problem { get; private set; }
    public GuideFacts Facts { get; private set; } = null!;
    private EventGuide _guide = null!;

    private async Task<IActionResult?> LoadAsync()
    {
        var kind = GuideKinds.FromSlug(Kind);
        var shell = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (kind is null || shell is null) return NotFound();
        var rights = await Access.ForEventAsync(Db, Me, shell.Id);
        if (!rights.Sees("agenda")) return StatusCode(StatusCodes.Status403Forbidden);
        if (!rights.Full || !Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        var e = await GuideBuilder.LoadEventAsync(Db, shell.Id);
        if (e is null) return NotFound();
        e.Brands = shell.Brands;
        Event = e;
        Id = e.Id;
        GuideKind = kind;
        await guides.EnsureAsync(e);
        _guide = await Db.EventGuides.AsNoTracking().FirstAsync(g => g.EventId == e.Id && g.Kind == kind);
        Days = GuideBuilder.ProgrammeDays(e, kind);
        Facts = GuideFacts.For(e, await guides.TravelAsync(e.VenueId));
        // Only files that can be opened: stored attachments, or web links
        var docIds = e.Documents.Select(d => d.Id).ToList();
        var stored = (await Db.DocumentFiles.AsNoTracking().Where(f => docIds.Contains(f.DocumentId)).Select(f => f.DocumentId).ToListAsync()).ToHashSet();
        Documents = e.Documents.Where(d => stored.Contains(d.Id) || d.Url.StartsWith("https://") || d.Url.StartsWith("http://")).OrderBy(d => d.Name).ToList();
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        Input = GuideContent.Parse(_guide.Content);
        FromAirportText = string.Join("\n", Input.FromAirport);
        GoingHomeText = string.Join("\n", Input.GoingHome);
        Stamp = _guide.UpdatedAt.Ticks;
        return Page();
    }

    // The form as posted → the guide's text (only this event's days and files)
    private void TakeForm()
    {
        static List<string> Lines(string? text) => (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        Input.FromAirport = Lines(FromAirportText);
        Input.GoingHome = Lines(GoingHomeText);
        var dates = Days.Select(d => d.Date).ToHashSet();
        Input.Days = Input.Days.Where(d => d.Date is not null && dates.Contains(d.Date)).ToList();
        var docs = Documents.Select(d => d.Id).ToHashSet();
        Input.DocumentIds = Input.DocumentIds.Where(docs.Contains).ToList();
    }

    // The live preview beside the editor: the guide as it would look with the text on screen, saved or not.
    // Nothing is written. Shown in a frame on this page only.
    public async Task<IActionResult> OnPostDraftAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        TakeForm();
        var view = await guides.ViewAsync(_guide, d => $"/events/{Event.Id}?handler=DownloadDocument&documentId={Uri.EscapeDataString(d.Id)}", Input);
        if (view is null) return NotFound();
        Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
        return Partial("/Pages/Guide/_GuidePage.cshtml", new GuidePage(view, Event.City, view.Version(), null, null,
            $"/events/{Event.Id}/guides/{GuideKinds.Slug(GuideKind)}/edit", _guide.Enabled, $"/events/{Event.Id}", Embedded: true));
    }

    public async Task<IActionResult> OnPostAsync(string? then)
    {
        if (await LoadAsync() is { } stop) return stop;
        TakeForm();
        if (!await guides.SaveContentAsync(_guide, Input, new DateTime(Stamp, DateTimeKind.Unspecified), Me))
        {
            Problem = "Someone else saved this guide while you were editing, so your changes were not saved yet. Open Preview in a new tab to see theirs, then press Save again to keep yours.";
            Stamp = (await Db.EventGuides.AsNoTracking().Where(g => g.Id == _guide.Id).Select(g => g.UpdatedAt).FirstAsync()).Ticks;
            return Page();
        }
        Flash(_guide.Enabled ? "Saved. Everyone with the link sees the changes." : "Saved. The link is off, so only the team can see it for now.");
        var slug = GuideKinds.Slug(GuideKind);
        var at = At is not null && StepTab.ContainsKey(At) ? At : null;
        if (then == "preview") return Redirect(PreviewUrl(BackTab ?? (at is null ? null : StepTab[at])));
        return Redirect($"/events/{Id}/guides/{slug}/edit" + (BackTab is { } b ? $"?back={b}" : "") + (at is null ? "" : $"#{at}"));
    }
}
