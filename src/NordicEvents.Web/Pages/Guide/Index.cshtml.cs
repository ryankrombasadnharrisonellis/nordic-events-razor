using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Services.Guides;

namespace NordicEvents.Web.Pages.Guide;

// A guide on its secret link: no login. A link that is off, replaced or unknown is simply "not found".
[AllowAnonymous]
public class IndexModel(AppDb db, GuideService guides) : PageModel
{
    [BindProperty(SupportsGet = true)] public string Token { get; set; } = "";
    public GuidePage Guide { get; private set; } = null!;

    private async Task<EventGuide?> FindAsync()
    {
        if (Token.Length is < 20 or > 40) return null;
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return await db.EventGuides.AsNoTracking().FirstOrDefaultAsync(g => g.Token == Token && g.Enabled);
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await FindAsync() is not { } g) return NotFound();
        var view = await guides.ViewAsync(g, d => $"/guide/{Token}?handler=File&documentId={Uri.EscapeDataString(d.Id)}");
        if (view is null) return NotFound();
        var city = await db.Events.Where(e => e.Id == g.EventId).Select(e => e.City).FirstOrDefaultAsync();
        Guide = new(view, city, view.Version(), $"/guide/{Token}?handler=Version");
        return Page();
    }

    // The open page asks this every minute; a new value means something changed
    public async Task<IActionResult> OnGetVersionAsync()
    {
        if (await FindAsync() is not { } g) return NotFound();
        var view = await guides.ViewAsync(g, d => d.Id);
        return view is null ? NotFound() : new JsonResult(new { v = view.Version() });
    }

    public async Task<IActionResult> OnGetFileAsync(string documentId)
    {
        if (await FindAsync() is not { } g) return NotFound();
        if (await guides.FileAsync(g, documentId) is not { } file) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Data, "application/octet-stream", file.FileName);
    }
}
