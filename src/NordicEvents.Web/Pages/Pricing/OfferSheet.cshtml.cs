using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Offers;

namespace NordicEvents.Web.Pages.Pricing;

// The printable offer sheet: poster or flyer, then the order form; or a product / supplement list. Each is its own printed page.
public class OfferSheetModel(AppDb db, IConfiguration config, IWebHostEnvironment env) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public OfferSheetView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        var s = await Db.OfferSheets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
        if (s is null) return NotFound();
        var e = await Db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == s.EventId);
        if (e is null) return NotFound();
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!OfferAccess.Sees(rights)) return StatusCode(StatusCodes.Status403Forbidden);
        View = await OfferSheetView.BuildAsync(Db, config, env, s, e, OfferSheetContent.Parse(s.Content), rights, OfferAccess.Edits(Me, rights));
        return Page();
    }
}
