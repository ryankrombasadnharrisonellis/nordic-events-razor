using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Offers;

namespace NordicEvents.Web.Pages.Pricing;

// Edit an offer sheet's prices and text. Saves only if nobody else saved since it was opened.
public class OfferEditModel(AppDb db, IConfiguration config) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty] public OfferSheetContent Input { get; set; } = new();
    [BindProperty] public string Title { get; set; } = "";
    [BindProperty] public string? HowItWorksText { get; set; }
    [BindProperty] public string? FormFieldsText { get; set; }
    [BindProperty] public string? FootnotesText { get; set; }
    [BindProperty] public long Stamp { get; set; }
    public OfferSheet Sheet { get; private set; } = null!;
    public Event Event { get; private set; } = null!;
    public string? Problem { get; private set; }
    public bool Genetic => Sheet.Kind == OfferKinds.Genetic;
    public bool Supplements => Sheet.Kind == OfferKinds.Supplements;
    [BindProperty] public string? LeadText { get; set; }
    public List<SupplementRows.Row> SupplementPreview { get; private set; } = [];
    public bool HasConfiguredOrderLink => !string.IsNullOrEmpty(config[$"Pricing:OrderUrls:{Event.Slug}"]);

    private async Task<IActionResult?> LoadAsync()
    {
        var s = await Db.OfferSheets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
        if (s is null) return NotFound();
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).FirstOrDefaultAsync(x => x.Id == s.EventId);
        if (e is null) return NotFound();
        if (!OfferAccess.Edits(Me, await Access.ForEventAsync(Db, Me, e.Id))) return StatusCode(StatusCodes.Status403Forbidden);
        Sheet = s; Event = e;
        if (s.Kind == OfferKinds.Supplements) SupplementPreview = await SupplementRows.LoadAsync(Db, e, OfferSheetContent.Parse(s.Content).LeadManufacturers);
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

    public async Task<IActionResult> OnPostAsync(string? then)
    {
        if (await LoadAsync() is { } stop) return stop;
        Input.HowItWorks = [HowItWorksText ?? ""];
        Input.FormFields = [FormFieldsText ?? ""];
        Input.Footnotes = [FootnotesText ?? ""];
        Input.LeadManufacturers = [LeadText ?? ""];
        var json = Input.Clean().ToJson();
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
