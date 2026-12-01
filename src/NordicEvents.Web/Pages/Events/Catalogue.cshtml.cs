using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Events;

// Add from the catalogue without leaving the event (the Node app's CataloguePicker): each item shows whether it's free
// for this event's dates, or which other event already has it booked then - so a clash is seen before it's added.
public class CatalogueModel(AppDb db, MaterialsService materials) : AppPage(db)
{
    public const int PageSize = 40;
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Kind { get; set; }
    [BindProperty(SupportsGet = true)] public string? Box { get; set; }
    [BindProperty(SupportsGet = true)] public bool Free { get; set; }
    [BindProperty(SupportsGet = true)] public int Limit { get; set; } = PageSize;

    public Event Event { get; private set; } = null!;
    public sealed record Row(CatalogueItem Item, MaterialBookings.Availability? Availability, int OnList, int Reserved);
    public List<Row> Rows { get; private set; } = [];
    public int Total { get; private set; }
    public Dictionary<MaterialKind, int> Counts { get; private set; } = [];
    public bool CanOverride { get; private set; }
    public List<(string Key, string Title)> Boxes { get; private set; } = [];

    public static int DefaultQty(CatalogueItem i) => i.Kind == MaterialKind.Digital ? 1 : i.UsualQty ?? (i.Kind is MaterialKind.Print or MaterialKind.Design ? 50 : 1);

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).Include(x => x.Kit).FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!rights.Sees("kit") || !MaterialsService.MayChange(Me, rights) || !RecordService.CanOpen(Kinds.Kit, Me, rights, null)) return StatusCode(StatusCodes.Status403Forbidden);
        CanOverride = await MaterialBookings.CanOverrideAsync(Db, Me);
        var days = Math.Min(7, (int)Math.Round((e.EndDate.Date - e.StartDate.Date).TotalDays) + 1);
        Boxes = [("pre", "Before the event"), ("", "Whole event"), .. Enumerable.Range(1, days).Select(i => (i.ToString(), $"Day {i} box"))];
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        var items = await Db.CatalogueItems.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).ToListAsync();
        Counts = items.GroupBy(i => i.Kind).ToDictionary(g => g.Key, g => g.Count());
        var words = (Q ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var picked = items.Where(i => Kind is null || Fmt.Code(i.Kind) == Kind)
            .Where(i => words.All(w => $"{i.Name} {i.Sku} {i.Section} {i.Format} {i.Language} {i.BrandLabel}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var committed = await MaterialBookings.CommitmentsAsync(Db, picked.Where(i => MaterialBookings.Counted.Contains(i.Kind)).Select(i => i.Id).ToList());
        var rows = picked.Select(i =>
        {
            var mine = Event.Kit.Where(k => k.CatalogueItemId == i.Id).ToList();
            var reserved = mine.Where(k => MaterialBookings.Planned.Contains(k.Status) && k.Status != KitStatus.ToOrder).Sum(k => k.Quantity);
            return new Row(i, MaterialBookings.AvailabilityOf(i, Event, committed), mine.Sum(k => k.Quantity), reserved);
        }).Where(r => !Free || r.Availability is null || r.Availability.Free > r.Reserved).ToList();
        Total = rows.Count;
        Rows = rows.Take(Math.Clamp(Limit, PageSize, 2000)).ToList();
        return Page();
    }

    public string Link(string? kind, int? limit = null) =>
        QueryHelpers.AddQueryString($"/events/{Id}/catalogue", new Dictionary<string, string?>
        {
            ["q"] = Q, ["box"] = Box, ["free"] = Free ? "true" : null, ["kind"] = kind,
            ["limit"] = limit is > PageSize ? limit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null
        });

    public async Task<IActionResult> OnPostAsync(string itemId, int quantity, string? dayBox, bool toOrder, bool allowClash)
    {
        if (await LoadAsync() is { } stop) return stop;
        TempData["EventCatalogueItem"] = itemId;
        try { TempData["EventCatalogueAdded"] = await materials.AddFromCatalogueAsync(Event.Id, itemId, quantity, dayBox, toOrder, allowClash && CanOverride, Me) + "."; }
        catch (UserError ex) { TempData["EventCatalogueProblem"] = ex.Message; }
        return Redirect(Link(Kind, Limit) + "#item-" + Uri.EscapeDataString(itemId));
    }
}
