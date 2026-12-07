using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Offers;

namespace NordicEvents.Web.Pages.Pricing;

// Edit an offer sheet's prices and text, with a live preview beside the form (as the guide editor).
// Saves only if nobody else saved since it was opened.
public class OfferEditModel(AppDb db, IConfiguration config, IWebHostEnvironment env) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty] public OfferSheetContent Input { get; set; } = new();
    [BindProperty] public string Title { get; set; } = "";
    [BindProperty] public string? HowItWorksText { get; set; }
    [BindProperty] public string? FormFieldsText { get; set; }
    [BindProperty] public string? FootnotesText { get; set; }
    [BindProperty] public string? LeadText { get; set; }
    // Product offers: the ticked products, and any typed event price per product
    [BindProperty] public List<string> Picked { get; set; } = [];
    [BindProperty] public Dictionary<string, decimal?> Prices { get; set; } = [];
    [BindProperty] public long Stamp { get; set; }
    public OfferSheet Sheet { get; private set; } = null!;
    public Event Event { get; private set; } = null!;
    public string? Problem { get; private set; }
    public bool Genetic => Sheet.Kind == OfferKinds.Genetic;
    public bool Supplements => Sheet.Kind == OfferKinds.Supplements;
    public bool Products => Sheet.Kind == OfferKinds.Products;
    public bool FromEvent { get; private set; }
    public List<ProductRows.Row> EventOffers { get; private set; } = [];
    public List<SupplementRows.Row> SupplementPreview { get; private set; } = [];
    public List<Product> AllProducts { get; private set; } = [];
    public bool HasConfiguredOrderLink => !string.IsNullOrEmpty(config[$"Pricing:OrderUrls:{Event.Slug}"]);
    private EventRights _rights = null!;

    private async Task<IActionResult?> LoadAsync()
    {
        var s = await Db.OfferSheets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
        if (s is null) return NotFound();
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).FirstOrDefaultAsync(x => x.Id == s.EventId);
        if (e is null) return NotFound();
        _rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!OfferAccess.Edits(Me, _rights)) return StatusCode(StatusCodes.Status403Forbidden);
        Sheet = s; Event = e;
        if (s.Kind == OfferKinds.Supplements) SupplementPreview = await SupplementRows.LoadAsync(Db, e, OfferSheetContent.Parse(s.Content).LeadManufacturers);
        FromEvent = s.Kind == OfferKinds.Products && OfferSheetContent.Parse(s.Content).FromEvent;
        if (FromEvent) EventOffers = await ProductRows.FromEventAsync(Db, e, OfferSheetContent.Parse(s.Content));
        else if (s.Kind == OfferKinds.Products) AllProducts = await ProductRows.AllAsync(Db);
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        Input = OfferSheetContent.Parse(Sheet.Content);
        Title = Sheet.Title;
        HowItWorksText = string.Join("\n", Input.HowItWorks);
        FormFieldsText = string.Join("\n", Input.FormFields);
        FootnotesText = string.Join("\n", Input.Footnotes);
        LeadText = string.Join("\n", Input.LeadManufacturers);
        Stamp = Sheet.UpdatedAt.Ticks;
        return Page();
    }

    // The form as posted → the sheet's content (product offers keep only products that are for sale)
    private OfferSheetContent TakeForm()
    {
        Input.HowItWorks = [HowItWorksText ?? ""];
        Input.FormFields = [FormFieldsText ?? ""];
        Input.Footnotes = [FootnotesText ?? ""];
        Input.LeadManufacturers = [LeadText ?? ""];
        Input.FromEvent = FromEvent;
        if (Products && !FromEvent)
        {
            var forSale = AllProducts.Select(p => p.Id).ToHashSet();
            Input.Items = Picked.Where(forSale.Contains).Distinct().Select(id => new OfferItem { ProductId = id, Price = Prices.GetValueOrDefault(id) }).ToList();
        }
        return Input.Clean();
    }

    // The live preview beside the editor: the sheet as it would print with the text on screen, saved or not.
    // Nothing is written. Shown in a frame on this page only.
    public async Task<IActionResult> OnPostDraftAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        var view = await OfferSheetView.BuildAsync(Db, config, env, Sheet, Event, TakeForm(), _rights, canEdit: true, embedded: true);
        Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
        return Partial("_OfferSheetDocument", view);
    }

    public async Task<IActionResult> OnPostAsync(string? then)
    {
        if (await LoadAsync() is { } stop) return stop;
        var json = TakeForm().ToJson();
        var title = string.IsNullOrWhiteSpace(Title) ? Sheet.Title : Title.Trim()[..Math.Min(120, Title.Trim().Length)];
        var seen = new DateTime(Stamp, DateTimeKind.Utc);
        await using var tx = await Db.Database.BeginTransactionAsync();
        var n = await Db.OfferSheets.Where(s => s.Id == Sheet.Id && s.UpdatedAt == seen).ExecuteUpdateAsync(x => x
            .SetProperty(s => s.Content, json).SetProperty(s => s.Title, title).SetProperty(s => s.UpdatedAt, DateTime.UtcNow).SetProperty(s => s.UpdatedById, Me.Id));
        if (n == 0)
        {
            Problem = "Someone else saved this offer sheet while you were editing, so your changes were not saved yet. Press Save again to keep yours.";
            Stamp = (await Db.OfferSheets.AsNoTracking().Where(s => s.Id == Sheet.Id).Select(s => s.UpdatedAt).FirstAsync()).Ticks;
            return Page();
        }
        Db.Activities.Add(new() { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "OfferSheet", EntityId = Sheet.Id, Summary = $"Edited the offer sheet {title}" });
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        Flash("Offer sheet saved.");
        return Redirect(then == "print" ? $"/pricing/offers/{Sheet.Id}" : $"/pricing/offers/{Sheet.Id}/edit");
    }
}
