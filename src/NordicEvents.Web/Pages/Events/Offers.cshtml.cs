using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services.Offers;

namespace NordicEvents.Web.Pages.Events;

// Event offers on one screen (Ryan, 8 Dec: adding offers one by one was tedious): the whole Products list, tick what
// is on offer at the event, one discount and one promo code for all of them, Save. A price or code typed on a row
// overrides the general one for that product. Unticking a product takes its offer off the event.
public class OffersModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty] public List<string> Picked { get; set; } = [];
    [BindProperty] public Dictionary<string, string?> Prices { get; set; } = [];
    [BindProperty] public Dictionary<string, string?> Codes { get; set; } = [];
    [BindProperty] public int Discount { get; set; } = 15;
    [BindProperty] public string? Code { get; set; }
    [BindProperty] public DateTime? ValidUntil { get; set; }
    // 1 product currency = ? event currency, for products priced in another currency (kept in the event's settings)
    [BindProperty] public Dictionary<string, string?> Rates { get; set; } = [];

    public Event Event { get; private set; } = null!;
    public List<Product> Products { get; private set; } = [];
    public Dictionary<string, EventOffer> Existing { get; private set; } = [];
    public List<string> Problems { get; private set; } = [];
    public List<string> RateCurrencies { get; private set; } = [];
    public bool CanSetRates { get; private set; }
    private EventRights _rights = null!;

    private static Dictionary<string, decimal> ReadRates(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<Dictionary<string, decimal>>(json, Json.Options) ?? []; }
        catch (JsonException) { return []; }
    }

    // Product price → event currency (null: no exchange rate in the event's settings, so a price must be typed)
    public decimal? Rate(Product p) => PlanCalculator.FxRate(Event, p.Currency) is { } r ? (decimal)r : null;
    public decimal? Suggested(Product p, int discount) => Rate(p) is { } r ? Math.Round(p.ListPrice * r * (100 - Math.Clamp(discount, 0, 90)) / 100m, 2, MidpointRounding.AwayFromZero) : null;
    public static string Num(decimal? d) => d?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
    // Promo codes as on the single offer form: capitals, no spaces
    public static string? CleanCode(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var c = Regex.Replace(s.ToUpperInvariant(), @"\s+", "");
        return c.Length > 40 ? c[..40] : c;
    }

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).Include(x => x.Offers).ThenInclude(o => o.Product)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        _rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!_rights.Sees("sales") || !_rights.Money || !RecordService.CanOpen(Kinds.Offers, Me, _rights, null)) return StatusCode(StatusCodes.Status403Forbidden);
        Products = await ProductRows.AllAsync(Db);
        RateCurrencies = Products.Select(p => p.Currency).Where(c => !string.IsNullOrEmpty(c) && c != e.Currency).Distinct().Order().ToList();
        // Same people as the event settings' "VAT & exchange rates"
        CanSetRates = (Access.CanEdit(Me.Role) && (_rights.Full || _rights.CanEditEvent)) || (Me.Role == Role.Finance && (!_rights.Custom || _rights.Edits("budget")));
        Existing = e.Offers.GroupBy(o => o.ProductId).ToDictionary(g => g.Key, g => g.First());
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        // Start from what most of the event's offers already use
        var offers = Event.Offers.Where(o => o.Product is not null).ToList();
        var pcts = offers.Select(o => Rate(o.Product!) is { } r && o.Product!.ListPrice > 0 ? (int?)Math.Round((1 - o.EventPrice / (o.Product.ListPrice * r)) * 100) : null)
            .OfType<int>().Where(p => p is >= 0 and <= 90).ToList();
        Discount = pcts.Count > 0 ? pcts.GroupBy(p => p).OrderByDescending(g => g.Count()).First().Key : 15;
        Code = offers.Select(o => o.PromoCode).OfType<string>().GroupBy(c => c).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        ValidUntil = offers.Select(o => o.ValidUntil).OfType<DateTime>().GroupBy(d => d.Date).OrderByDescending(g => g.Count()).Select(g => (DateTime?)g.Key).FirstOrDefault()
            ?? (Event.DatesTbc ? null : Event.EndDate.Date);
        Picked = [.. Existing.Keys];
        var known = ReadRates(Event.FxRates);
        foreach (var c in RateCurrencies) Rates[c] = known.TryGetValue(c, out var r) ? r.ToString("0.######", CultureInfo.InvariantCulture) : "";
        // A row shows its own price / code only when it differs from what the general discount and code give
        foreach (var o in offers)
        {
            if (Suggested(o.Product!, Discount) != Math.Round(o.EventPrice, 2)) Prices[o.ProductId] = Num(o.EventPrice);
            if (o.PromoCode != CleanCode(Code)) Codes[o.ProductId] = o.PromoCode ?? "";
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        Discount = Math.Clamp(Discount, 0, 90);
        var code = CleanCode(Code);
        var until = ValidUntil is { } u ? Values.Midday(u) : (DateTime?)null;
        var picked = Picked.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet();
        var byId = Products.ToDictionary(p => p.Id);

        // Exchange rates typed here go into the event's settings and price the products straight away
        Dictionary<string, decimal>? newRates = null;
        if (CanSetRates)
        {
            var rates = ReadRates(Event.FxRates);
            foreach (var c in RateCurrencies)
            {
                var raw = Rates.GetValueOrDefault(c)?.Trim().Replace(',', '.');
                if (string.IsNullOrEmpty(raw)) { rates.Remove(c); continue; }
                if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var r) && r > 0) rates[c] = r;
                else Problems.Add($"The {c} exchange rate must be a number above 0");
            }
            var before = ReadRates(Event.FxRates);
            if (!before.OrderBy(k => k.Key).SequenceEqual(rates.OrderBy(k => k.Key))) newRates = rates;
            Event.FxRates = rates.Count == 0 ? null : JsonSerializer.Serialize(rates);
        }

        // Work out every ticked product's price and code first: nothing is saved if one can't be priced
        var plan = new List<(Product P, decimal Price, string? Code)>();
        foreach (var id in picked)
        {
            if (!byId.TryGetValue(id, out var p)) continue; // no longer for sale
            decimal? price = null;
            var typed = Prices.GetValueOrDefault(id);
            if (!string.IsNullOrWhiteSpace(typed))
            {
                if (decimal.TryParse(typed.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var t) && t >= 0) price = Math.Round(t, 2);
                else { Problems.Add($"{p.Name}: the event price must be an amount of 0 or more"); continue; }
            }
            price ??= Suggested(p, Discount);
            if (price is null) { Problems.Add($"{p.Name}: type its event price - there is no {p.Currency} → {Event.Currency} exchange rate in the event's settings"); continue; }
            var own = Codes.GetValueOrDefault(id);
            plan.Add((p, price.Value, string.IsNullOrWhiteSpace(own) ? code : CleanCode(own)));
        }
        if (Problems.Count > 0) return Page();

        await using var tx = await Db.Database.BeginTransactionAsync();
        if (newRates is not null)
        {
            var ev = await Db.Events.FirstAsync(x => x.Id == Event.Id);
            ev.FxRates = Event.FxRates;
            Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "Event", EntityId = Event.Id,
                Summary = $"Updated exchange rates ({string.Join(", ", newRates.Select(r => $"1 {r.Key} = {r.Value.ToString("0.######", CultureInfo.InvariantCulture)} {Event.Currency}"))})" });
        }
        var current = await Db.Offers.Where(o => o.EventId == Event.Id).ToListAsync();
        int added = 0, changed = 0, removed = 0;
        foreach (var (p, price, c) in plan)
        {
            var o = current.FirstOrDefault(x => x.ProductId == p.Id);
            if (o is null)
            {
                Db.Offers.Add(new EventOffer { EventId = Event.Id, ProductId = p.Id, EventPrice = price, PromoCode = c, ValidUntil = until });
                added++;
            }
            else if (o.EventPrice != price || o.PromoCode != c || o.ValidUntil?.Date != until?.Date)
            {
                o.EventPrice = price; o.PromoCode = c;
                if (o.ValidUntil?.Date != until?.Date) o.ValidUntil = until;
                changed++;
            }
        }
        // Unticked products leave the event (products no longer for sale are left as they are)
        foreach (var o in current.Where(o => byId.ContainsKey(o.ProductId) && !picked.Contains(o.ProductId)))
        {
            if (!RecordService.MayDelete(Kinds.Offers, Me, _rights, o)) return StatusCode(StatusCodes.Status403Forbidden);
            Db.Offers.Remove(o);
            removed++;
        }
        if (added + changed + removed == 0 && newRates is null)
        {
            Flash("Nothing to save - the offers were already like that.");
            return Redirect($"/events/{Event.Id}?tab=sales");
        }
        var summary = string.Join(", ", new[] { (added, "added"), (changed, "changed"), (removed, "taken off") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}"));
        if (summary.Length > 0) Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "EventOffer", Summary = $"Event offers: {summary}" });
        else summary = "exchange rate updated";
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        Flash($"Event offers saved: {summary}.");
        return Redirect($"/events/{Event.Id}?tab=sales");
    }
}
