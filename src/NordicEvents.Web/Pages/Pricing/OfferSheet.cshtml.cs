using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Offers;

namespace NordicEvents.Web.Pages.Pricing;

// The printable offer sheet: poster or flyer, then the order form. Each is its own printed page.
public class OfferSheetModel(AppDb db, IConfiguration config, IWebHostEnvironment env) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public OfferSheet Sheet { get; private set; } = null!;
    public Event Event { get; private set; } = null!;
    public OfferSheetContent C { get; private set; } = new();
    public bool CanEdit { get; private set; }
    public string OffersUntil { get; private set; } = "";
    public List<SupplementRows.Row> Supplements { get; private set; } = [];
    public string? OrderLink { get; private set; }
    public string? SupplementNote { get; private set; }
    public bool SeesStock { get; private set; }
    // The Nordic Health logo, once its file is added to wwwroot/brand (never redrawn); else the Nordic + dnalife lockup
    public string SupplementLogo => System.IO.File.Exists(Path.Combine(env.WebRootPath, "brand", "nordic-health.png")) ? "/brand/nordic-health.png" : "/brand/nordic-dnalife.png";

    public async Task<IActionResult> OnGetAsync()
    {
        var s = await Db.OfferSheets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
        if (s is null) return NotFound();
        var e = await Db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == s.EventId);
        if (e is null) return NotFound();
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!OfferAccess.Sees(rights)) return StatusCode(StatusCodes.Status403Forbidden);
        Sheet = s; Event = e; C = OfferSheetContent.Parse(s.Content);
        CanEdit = OfferAccess.Edits(Me, rights);
        OffersUntil = C.OffersUntil ?? $"Offers available until {Fmt.Date(Tz.Local(e.EndDate, e.Timezone), "dddd d MMMM")}";
        if (s.Kind == OfferKinds.Supplements)
        {
            SeesStock = rights.Sees("kit");
            if (SeesStock) Supplements = await SupplementRows.LoadAsync(Db, e, C.LeadManufacturers);
            SupplementNote = SupplementRows.Footnote(C.Footnote, e, Supplements.Count);
            var configured = config[$"Pricing:OrderUrls:{e.Slug}"];
            OrderLink = C.PayLink ?? (Uri.TryCreate(configured, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri : null);
        }
        return Page();
    }
}
