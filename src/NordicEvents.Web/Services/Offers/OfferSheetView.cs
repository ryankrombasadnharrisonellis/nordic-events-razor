using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services.Offers;

// Everything the printed offer sheet shows. Built the same way for the sheet itself and for the editor's live preview
// (where C is the text on screen, saved or not).
public sealed class OfferSheetView
{
    public required OfferSheet Sheet { get; init; }
    public required Event Event { get; init; }
    public required OfferSheetContent C { get; init; }
    public bool CanEdit { get; init; }
    public bool Embedded { get; init; }
    public string OffersUntil { get; init; } = "";
    public List<SupplementRows.Row> Supplements { get; init; } = [];
    public List<ProductRows.Row> Products { get; init; } = [];
    public string? OrderLink { get; init; }
    public string? SupplementNote { get; init; }
    public bool SeesStock { get; init; }
    public string SupplementLogo { get; init; } = "/brand/nordic-dnalife.png";

    public static async Task<OfferSheetView> BuildAsync(AppDb db, IConfiguration config, IWebHostEnvironment env,
        OfferSheet sheet, Event e, OfferSheetContent c, EventRights rights, bool canEdit, bool embedded = false)
    {
        var configured = config[$"Pricing:OrderUrls:{e.Slug}"];
        var orderLink = c.PayLink ?? (Uri.TryCreate(configured, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo) ? u.AbsoluteUri : null);
        var seesStock = rights.Sees("kit");
        var supplements = sheet.Kind == OfferKinds.Supplements && seesStock ? await SupplementRows.LoadAsync(db, e, c.LeadManufacturers) : [];
        return new()
        {
            Sheet = sheet, Event = e, C = c, CanEdit = canEdit, Embedded = embedded,
            OffersUntil = c.OffersUntil ?? $"Offers available until {Fmt.Date(Tz.Local(e.EndDate, e.Timezone), "dddd d MMMM")}",
            Supplements = supplements,
            Products = sheet.Kind != OfferKinds.Products ? [] : c.FromEvent ? await ProductRows.FromEventAsync(db, e, c) : await ProductRows.LoadAsync(db, c),
            SeesStock = seesStock,
            SupplementNote = sheet.Kind == OfferKinds.Supplements ? SupplementRows.Footnote(c.Footnote, e, supplements.Count) : null,
            OrderLink = sheet.Kind is OfferKinds.Supplements or OfferKinds.Products ? orderLink : null,
            // The Nordic Health logo, once its file is added to wwwroot/brand (never redrawn); else the Nordic + dnalife lockup
            SupplementLogo = File.Exists(Path.Combine(env.WebRootPath, "brand", "nordic-health.png")) ? "/brand/nordic-health.png" : "/brand/nordic-dnalife.png",
        };
    }
}
