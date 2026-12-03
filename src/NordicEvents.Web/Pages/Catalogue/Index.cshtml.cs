using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Catalogue;

// Catalogue of everything Nordic owns or prints for events (Node: Catalogue.jsx + GET /catalogue). Tabs by kind of
// material, search and filters, cards grouped by section (past-event items by event). ?plan=<eventId> turns on
// planning mode (+ Add on each card, free-for-these-dates warnings); ?list=<listId> turns on list mode (+ Add to list).
public class IndexModel(AppDb db, MaterialsService materials) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Brand { get; set; }
    [BindProperty(SupportsGet = true)] public string? Language { get; set; }
    [BindProperty(SupportsGet = true)] public string? Where { get; set; }
    [BindProperty(SupportsGet = true)] public string? Currency { get; set; }
    [BindProperty(SupportsGet = true)] public string? Plan { get; set; }
    [BindProperty(SupportsGet = true)] public string? List { get; set; }
    // The "Plan for an event" panel: step 1 picks the event (?for=, "none" = not for one event), step 2 what to do
    // (?use= materials | new | a checklist's id). Both arrive together and send the person to the right mode.
    [BindProperty(SupportsGet = true)] public string? For { get; set; }
    [BindProperty(SupportsGet = true)] public string? Use { get; set; }

    [BindProperty(SupportsGet = true)] public string? Section { get; set; }
    [BindProperty(SupportsGet = true)] public string? Group { get; set; }
    [BindProperty(SupportsGet = true)] public string? Sort { get; set; }
    public sealed record SectionTile(string Name, int Count, CatalogueItem Preview);
    public List<SectionTile> Sections { get; private set; } = [];
    public static readonly (string Key, string Label)[] GroupOptions =
        [("section", "Section"), ("brand", "Brand"), ("language", "Language"), ("format", "Format"), ("location", "Storage location"), ("none", "No grouping")];

    public sealed record Card(CatalogueItem Item, int Out, int Booked, int OnEvent, int ReservedForEvent, MaterialBookings.Availability? Availability, int OnList);
    public CatalogueRules.Tab Current => CatalogueRules.TabOf(Tab);
    public Dictionary<string, int> TabCounts { get; private set; } = [];
    public Dictionary<string, int> InTransit { get; private set; } = [];
    public List<CatalogueItem> InTab { get; private set; } = [];
    public List<(string Group, List<Card> Cards)> Groups { get; private set; } = [];
    public int Shown { get; private set; }
    public bool CanEdit => CatalogueShared.MayEdit(Me);
    public Event? PlanEvent { get; private set; }
    public CatalogueList? ListBeingMade { get; private set; }
    public int PlanItemsOnList { get; private set; }
    public List<Event> Upcoming { get; private set; } = [];
    public List<(CatalogueList List, int Items)> Lists { get; private set; } = [];
    // Planning mode: this event's packing checklists, so the next step is one click away
    public List<CatalogueList> EventLists { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (List == "new") return Redirect("/catalogue/lists/new");
        if (!string.IsNullOrEmpty(Use)) return StartPicking();
        PlanEvent = await CatalogueShared.PlanEventAsync(Db, Me, Plan);
        if (Plan is not null && PlanEvent is null) return CanEdit ? NotFound() : StatusCode(StatusCodes.Status403Forbidden);
        if (List is not null)
        {
            if (!CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
            ListBeingMade = await Db.CatalogueLists.AsNoTracking().Include(l => l.Items).Include(l => l.Event).FirstOrDefaultAsync(l => l.Id == List);
            if (ListBeingMade is null) return NotFound();
        }
        var all = await Db.CatalogueItems.AsNoTracking().Include(c => c.MadeForEvent).Where(c => c.Active)
            .OrderBy(c => c.Category).ThenBy(c => c.Name).ToListAsync();
        TabCounts = CatalogueRules.Tabs.ToDictionary(t => t.Key, t => all.Count(t.Has));
        InTransit = await BoxShipping.InTransitCountsAsync(Db);
        InTab = all.Where(Current.Has).ToList();
        Sections = InTab.GroupBy(SectionName).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SectionTile(g.Key, g.Count(), g.FirstOrDefault(i => ProfilePhoto.WebLink(i.ImageUrl) is not null) ?? g.First())).ToList();
        var committed = await MaterialBookings.CommitmentsAsync(Db);
        var words = (Q ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var onList = ListBeingMade?.Items.ToDictionary(x => x.CatalogueItemId, x => x.Quantity) ?? [];
        var cards = InTab.Where(i =>
                words.All(w => $"{i.Name} {i.Sku} {i.Section} {i.Format} {i.BrandLabel} {i.Language} {i.MadeForEvent?.Name}".Contains(w, StringComparison.OrdinalIgnoreCase))
                && (Section is null || SectionName(i) == Section)
                && (string.IsNullOrEmpty(Brand) || i.BrandLabel == Brand) && (string.IsNullOrEmpty(Language) || i.Language == Language)
                && (string.IsNullOrEmpty(Where) || i.StoredAt == Where) && (string.IsNullOrEmpty(Currency) || i.Currency == Currency))
            .Select(i =>
            {
                var rows = committed.GetValueOrDefault(i.Id, []);
                var e = PlanEvent;
                return new Card(i, rows.Where(r => MaterialBookings.Out.Contains(r.Status)).Sum(r => r.Qty), rows.Where(r => MaterialBookings.Planned.Contains(r.Status)).Sum(r => r.Qty),
                    e is null ? 0 : e.Kit.Where(k => k.CatalogueItemId == i.Id && k.Status != KitStatus.NotNeeded).Sum(k => k.Quantity),
                    e is null ? 0 : rows.Where(r => r.EventId == e.Id).Sum(r => r.Qty),
                    e is null ? null : MaterialBookings.AvailabilityOf(i, e, committed), onList.GetValueOrDefault(i.Id));
            }).ToList();
        Shown = cards.Count;
        cards = Sort switch
        {
            "name" => cards.OrderBy(c => c.Item.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            "newest" => cards.OrderByDescending(c => c.Item.Version).ThenBy(c => c.Item.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => cards
        };
        var grouped = cards.GroupBy(c => Group switch
        {
            "brand" => c.Item.BrandLabel ?? "Brand not recorded",
            "language" => c.Item.Language ?? "Language not recorded",
            "format" => c.Item.Format ?? "Format not recorded",
            "location" => c.Item.StoredAt ?? "Storage not recorded",
            "none" => Current.Title,
            _ => SectionName(c.Item)
        });
        Groups = ((Group is null or "section") && Current.Key == "past"
            ? grouped.OrderByDescending(g => g.Max(c => c.Item.MadeForEvent?.StartDate ?? DateTime.MinValue))
            : grouped.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => (g.Key, g.ToList())).ToList();
        if (PlanEvent is not null) PlanItemsOnList = all.Count(i => PlanEvent.Kit.Any(k => k.CatalogueItemId == i.Id && k.Status != KitStatus.NotNeeded));
        if (CanEdit && PlanEvent is null && ListBeingMade is null)
        {
            Upcoming = await CatalogueShared.UpcomingAsync(Db);
            Lists = (await Db.CatalogueLists.AsNoTracking().OrderByDescending(l => l.UpdatedAt).Select(l => new { l, n = l.Items.Count }).ToListAsync()).Select(x => (x.l, x.n)).ToList();
        }
        if (PlanEvent is not null)
            EventLists = await Db.CatalogueLists.AsNoTracking().Where(l => l.EventId == PlanEvent.Id).OrderByDescending(l => l.UpdatedAt).ToListAsync();
        return Page();
    }

    private IActionResult StartPicking()
    {
        var eventId = For is null or "" or "none" ? null : For;
        var tab = $"/catalogue?tab={Uri.EscapeDataString(Current.Key)}";
        return Use switch
        {
            "materials" when eventId is not null => Redirect($"{tab}&plan={Uri.EscapeDataString(eventId)}"),
            "materials" => Redirect(tab), // no event chosen: back to the panel
            "new" => Redirect("/catalogue/lists/new" + (eventId is null ? "" : $"?eventId={Uri.EscapeDataString(eventId)}")),
            _ => Redirect($"{tab}&list={Uri.EscapeDataString(Use!)}")
        };
    }

    private string SectionName(CatalogueItem item) => Current.Key == "past"
        ? item.MadeForEvent?.Name ?? item.Section ?? "Not linked to an event"
        : item.Section ?? Fmt.Label(item.Category);

    public IEnumerable<string> Options(Func<CatalogueItem, string?> pick) => InTab.Select(pick).OfType<string>().Where(s => s.Length > 0).Distinct().Order(StringComparer.OrdinalIgnoreCase);

    // Keep the current tab, search, filters and mode in every link and form
    public string Link(string? tab = null, string? plan = "", string? list = "", string? section = "", bool clearFilters = false)
    {
        var q = new List<string>();
        void Add(string k, string? v) { if (!string.IsNullOrEmpty(v)) q.Add($"{k}={Uri.EscapeDataString(v)}"); }
        Add("tab", tab ?? Current.Key);
        if (tab is null && !clearFilters)
        {
            Add("q", Q); Add("brand", Brand); Add("language", Language); Add("where", Where); Add("currency", Currency);
            Add("section", section == "" ? Section : section); Add("group", Group); Add("sort", Sort);
        }
        Add("plan", plan == "" ? Plan : plan);
        Add("list", list == "" ? List : list);
        return "/catalogue" + (q.Count > 0 ? "?" + string.Join("&", q) : "");
    }

    public string ItemLink(string id) => QueryHelpers.AddQueryString($"/catalogue/{id}", new Dictionary<string, string?>
    {
        ["plan"] = Plan, ["list"] = List, ["back"] = Link()
    });

    public async Task<IActionResult> OnPostAddAsync(string itemId, int quantity, bool toOrder)
    {
        var e = await CatalogueShared.PlanEventAsync(Db, Me, Plan);
        if (e is null) return StatusCode(StatusCodes.Status403Forbidden);
        try { TempData["CatalogueAdded"] = await materials.AddFromCatalogueAsync(e.Id, itemId, quantity, null, toOrder, false, Me) + "."; }
        catch (UserError ex) { TempData["CatalogueProblem"] = ex.Message; }
        return BackToItem(itemId);
    }

    public async Task<IActionResult> OnPostAddToListAsync(string itemId, int quantity)
    {
        if (!CanEdit || string.IsNullOrEmpty(List)) return StatusCode(StatusCodes.Status403Forbidden);
        try { TempData["CatalogueAdded"] = await CatalogueShared.AddToListAsync(Db, Me, List, itemId, quantity) + "."; }
        catch (UserError ex) { TempData["CatalogueProblem"] = ex.Message; }
        return BackToItem(itemId);
    }

    private RedirectResult BackToItem(string itemId)
    {
        TempData["CatalogueItem"] = itemId;
        return Redirect(Link() + "#item-" + Uri.EscapeDataString(itemId));
    }
}
