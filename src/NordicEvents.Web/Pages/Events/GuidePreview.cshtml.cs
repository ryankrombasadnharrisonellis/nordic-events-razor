using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Pages.Guide;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Guides;

namespace NordicEvents.Web.Pages.Events;

// The team's preview of a guide, whether or not its link is on
public class GuidePreviewModel(AppDb db, GuideService guides) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Kind { get; set; } = "";
    public GuidePage Guide { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        var kind = GuideKinds.FromSlug(Kind);
        var e = await Db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (kind is null || e is null) return NotFound();
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!rights.Sees("agenda")) return StatusCode(StatusCodes.Status403Forbidden);
        var g = (await guides.EnsureAsync(e))[kind];
        var view = await guides.ViewAsync(g, d => $"/events/{e.Id}?handler=DownloadDocument&documentId={Uri.EscapeDataString(d.Id)}");
        if (view is null) return NotFound();
        var canEdit = rights.Full && Access.CanEdit(Me.Role);
        Guide = new(view, e.City, view.Version(), null, $"/events/{e.Id}/guides", canEdit ? $"/events/{e.Id}/guides/{GuideKinds.Slug(kind)}/edit" : null, g.Enabled, canEdit ? $"/events/{e.Id}" : null);
        return Page();
    }
}
