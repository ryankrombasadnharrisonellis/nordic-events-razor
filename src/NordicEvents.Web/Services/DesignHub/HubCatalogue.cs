using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Services.DesignHub;

// ── Link to the Design & Marketing Hub (Gabby's system, read only from here) ──────────────────────────────
// The hub is the master for catalogue items, codes, pictures and stock counts. This pulls its catalogue into our
// CatalogueItem table so events can book what the design team has, as they have it now:
//   • the catalogue files the hub serves to anyone (/cat/data/*.csv): every item, picture, section, language, status
//   • with a hub login (DESIGN_HUB_EMAIL / DESIGN_HUB_PASSWORD, ideally a read-only Viewer account Gabby makes):
//     new codes made in the hub, retired / removed items, replacement artwork, stock counts and where stock is kept
// Items are matched on their code (our Sku). Nothing is ever sent to the hub, and only fields the hub owns change.

public sealed record HubSettings(string? Url, string? Email, string? Password, TimeSpan Every)
{
    public bool On => Url is not null;
    public bool SignsIn => On && !string.IsNullOrEmpty(Email) && !string.IsNullOrEmpty(Password);

    public static HubSettings FromEnvironment()
    {
        var url = Environment.GetEnvironmentVariable("DESIGN_HUB_URL")?.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) url = null;
        var minutes = int.TryParse(Environment.GetEnvironmentVariable("DESIGN_HUB_PULL_MINUTES"), out var m) && m >= 5 ? m : 30;
        return new(url, Environment.GetEnvironmentVariable("DESIGN_HUB_EMAIL")?.Trim(),
            Environment.GetEnvironmentVariable("DESIGN_HUB_PASSWORD"), TimeSpan.FromMinutes(minutes));
    }
}

// What the hub holds, as read in one pull
public sealed class HubSnapshot
{
    public Dictionary<string, List<Dictionary<string, string>>> Files { get; } = [];
    public bool SignedIn { get; set; }
    public List<JsonElement> Stock { get; set; } = [];
    public List<JsonElement> MatFiles { get; set; } = [];
    public List<JsonElement> NewCodes { get; set; } = [];
    public List<JsonElement> MatCats { get; set; } = [];
    // Picture paths in the files that the hub has no file for (its own page shows "No picture yet" for these)
    public HashSet<string> MissingFiles { get; } = new(StringComparer.Ordinal);
}

public sealed record HubPullResult(int Added, int Updated, int TakenOut, int Total, bool SignedIn)
{
    public string Summary => $"Catalogue pulled from the Design & Marketing Hub: {Total} items" +
        (Added + Updated + TakenOut == 0 ? ", nothing changed" : $" ({string.Join(", ", new[] { Added > 0 ? $"{Added} new" : null, Updated > 0 ? $"{Updated} updated" : null, TakenOut > 0 ? $"{TakenOut} retired or removed" : null }.OfType<string>())})") +
        (SignedIn ? "" : " · stock counts and new codes need a hub login");
}

// The latest pull, for the Catalogue page (kept in memory: the app pulls again when it starts)
public sealed class HubPullStatus
{
    private readonly Lock gate = new();
    public DateTime? LastTry { get; private set; }
    public DateTime? LastSuccess { get; private set; }
    public string? Message { get; private set; }
    public bool Failed { get; private set; }
    public bool LoginRefused { get; private set; }

    public void Done(HubPullResult r) { lock (gate) { LastTry = LastSuccess = DateTime.UtcNow; Message = r.Summary; Failed = false; } }
    public void Problem(string message, bool loginRefused = false)
    {
        lock (gate) { LastTry = DateTime.UtcNow; Message = message; Failed = true; LoginRefused |= loginRefused; }
    }
}

public sealed class HubUnavailable(string message, bool loginRefused = false) : Exception(message)
{
    public bool LoginRefused { get; } = loginRefused;
}

public static partial class HubReader
{
    // The catalogue files the hub's materials page reads (public/cat/data), in its order
    public static readonly string[] Files = ["banners", "brochures", "clinical", "posters", "pricelists", "offers", "misc", "digital", "pastevents"];

    public static async Task<HubSnapshot> ReadAsync(HubSettings s, bool signIn, CancellationToken token)
    {
        using var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { BaseAddress = new Uri(s.Url! + "/"), Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NordicEvents-CataloguePull/1.0");
        var snap = new HubSnapshot();
        foreach (var f in Files)
        {
            using var res = await http.GetAsync($"cat/data/{f}.csv", token);
            if (!res.IsSuccessStatusCode) throw new HubUnavailable($"The hub didn't send its {f} list ({(int)res.StatusCode}).");
            snap.Files[f] = Csv.Read(await res.Content.ReadAsStringAsync(token));
        }
        if (snap.Files.Values.Sum(r => r.Count) == 0) throw new HubUnavailable("The hub sent an empty catalogue, so nothing was changed.");
        await CheckFilesAsync(http, snap, token);
        if (!signIn || !s.SignsIn) return snap;

        using (var login = await http.PostAsJsonAsync("api/login", new { email = s.Email, password = s.Password }, token))
        {
            if (login.StatusCode == HttpStatusCode.Unauthorized) throw new HubUnavailable("The hub refused the login in DESIGN_HUB_EMAIL / DESIGN_HUB_PASSWORD.", loginRefused: true);
            if (!login.IsSuccessStatusCode) throw new HubUnavailable($"The hub login didn't work ({(int)login.StatusCode}).");
        }
        using var data = await http.GetAsync("api/data", token);
        if (!data.IsSuccessStatusCode) throw new HubUnavailable($"The hub didn't send its data ({(int)data.StatusCode}).");
        using var doc = JsonDocument.Parse(await data.Content.ReadAsStreamAsync(token));
        List<JsonElement> Col(string name) =>
            doc.RootElement.TryGetProperty("data", out var d) && d.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.Clone()).ToList() : [];
        snap.SignedIn = true;
        snap.Stock = Col("stock");
        snap.MatFiles = Col("matfiles");
        snap.NewCodes = Col("newcodes");
        snap.MatCats = Col("matcats");
        try { await http.PostAsync("api/logout", null, token); } catch (HttpRequestException) { }
        return snap;
    }
}

public static partial class HubReader
{
    // Whether each picture path has a file on the hub: asked once per path (a file that's there stays there; a missing
    // one is asked again after a few hours, in case it has been added)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool There, DateTime Asked)> Known = new();

    private static async Task CheckFilesAsync(HttpClient http, HubSnapshot snap, CancellationToken token)
    {
        var paths = snap.Files.Values.SelectMany(rows => rows).SelectMany(r => new[] { r.GetValueOrDefault("thumbnail"), r.GetValueOrDefault("thumbnail_2") })
            .OfType<string>().Where(p => p.Length > 0 && !p.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !Uri.TryCreate(p, UriKind.Absolute, out _))
            .Distinct().ToList();
        var ask = paths.Where(p => !Known.TryGetValue(p, out var k) || (!k.There && DateTime.UtcNow - k.Asked > TimeSpan.FromHours(6))).ToList();
        await Parallel.ForEachAsync(ask, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, async (path, ct) =>
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, HubCatalogueMerge.HubPath(path));
            using var res = await http.SendAsync(head, ct);
            if (res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.NotFound) Known[path] = (res.IsSuccessStatusCode, DateTime.UtcNow);
        });
        foreach (var p in paths) if (Known.TryGetValue(p, out var k) && !k.There) snap.MissingFiles.Add(p);
    }
}

// Small RFC 4180 reader (quoted fields, commas and line breaks inside quotes), the same as the Node importer's
public static class Csv
{
    public static List<Dictionary<string, string>> Read(string text)
    {
        text = text.TrimStart('﻿');
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (row.Any(x => x.Length > 0)) rows.Add(row);
                row = [];
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        if (rows.Count == 0) return [];
        var head = rows[0].Select(h => h.Trim()).ToList();
        return rows.Skip(1).Select(r => head.Select((h, i) => (h, v: i < r.Count ? r[i].Trim() : "")).GroupBy(x => x.h).ToDictionary(g => g.Key, g => g.First().v)).ToList();
    }
}

// Demo rule (the repo and the demo are public): no real prices in names and notes. Same rules as prisma/materials.js.
public static partial class Prices
{
    [GeneratedRegex(@"\s*\((?=[^()]*\d)(?:[^()]*?(?:[£€$]|US\$|DKK|EUR|GBP|USD|AUD|SEK|CAD|kr)[^()]*)\)", RegexOptions.IgnoreCase)] private static partial Regex InBrackets();
    [GeneratedRegex(@"worth\s+", RegexOptions.IgnoreCase)] private static partial Regex Worth();
    [GeneratedRegex(@"(?:[£€$]|US\$)\s?\d[\d,]*(?:\.\d+)?|\b(?:DKK|EUR|GBP|USD|AUD|SEK|CAD|kr)\s?\d[\d,]*(?:\.\d+)?|\d[\d,]*(?:\.\d+)?\s?(?:DKK|EUR|GBP|USD|AUD|SEK|CAD|kr)\b", RegexOptions.IgnoreCase)] private static partial Regex Money();
    [GeneratedRegex(@"\bprice \[price\]", RegexOptions.IgnoreCase)] private static partial Regex PricePrice();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();
    [GeneratedRegex(@"\s+([.,;:])")] private static partial Regex SpaceBeforeStop();

    public static string? Strip(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = InBrackets().Replace(s, "");
        s = Worth().Replace(s, "");
        s = Money().Replace(s, "[price]");
        s = PricePrice().Replace(s, "price");
        s = Spaces().Replace(s, " ");
        return SpaceBeforeStop().Replace(s, "$1").Trim();
    }
}

// Turns a hub snapshot into catalogue items: the same field rules as the first import (prisma/materials.js)
public static partial class HubCatalogueMerge
{
    public sealed class Item(string sku, string name, CatalogueCategory category, MaterialKind kind, bool reusable, int stock)
    {
        public string Sku { get; } = sku;
        public string Name { get; } = name;
        public CatalogueCategory Category { get; } = category;
        public MaterialKind Kind { get; } = kind;
        public bool Reusable { get; } = reusable;
        public int Stock { get; set; } = stock;
        public string? BrandLabel, Section, Format, Language, Region, Version, Status, StoredAt, ImageUrl, Image2Url, SourceFile, DesignId, Edition, Notes, EventCode, Dimensions;
        public string Currency = "GBP";
        public int? Pages, UsualQty;
        public bool Active = true;
    }

    private static readonly Dictionary<string, string> BrandCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dnalife"] = "DNA", ["Nordic Labs"] = "NL", ["Nordic Health"] = "NH", ["Nordic Labs & dnalife"] = "NL", ["FuFu"] = "FF", ["Functional Future"] = "FF", ["Nordic VMS"] = "NL",
    };
    public static string? BrandCode(string? label) => label is not null && BrandCodes.TryGetValue(label, out var c) ? c : null;

    private static readonly Dictionary<string, CatalogueCategory> MiscCategory = new()
    {
        ["Stands & display"] = CatalogueCategory.Display, ["Table dressing"] = CatalogueCategory.TableCloth, ["Sample report folders"] = CatalogueCategory.Sample,
        ["Giveaways & merchandise"] = CatalogueCategory.Merchandise, ["Registration & admin"] = CatalogueCategory.Stationery, ["Stand set-up kit"] = CatalogueCategory.Stationery,
        ["Catering & serving"] = CatalogueCategory.Other, ["AV & tech"] = CatalogueCategory.AvEquipment,
    };
    // Codes made in the hub ("New code / file names"): category from the code's prefix. TK- and SI- are test kit and
    // shipping instructions, which the hub keeps out of the materials catalogue too.
    private static readonly Dictionary<string, (CatalogueCategory Cat, MaterialKind Kind)> Prefixes = new()
    {
        ["BN"] = (CatalogueCategory.RollUp, MaterialKind.Stock), ["BR"] = (CatalogueCategory.Brochure, MaterialKind.Print),
        ["CL"] = (CatalogueCategory.ClinicalHandout, MaterialKind.Print), ["PO"] = (CatalogueCategory.Poster, MaterialKind.Print),
        ["PL"] = (CatalogueCategory.PriceList, MaterialKind.Print), ["SO"] = (CatalogueCategory.OfferForm, MaterialKind.Print),
        ["MI"] = (CatalogueCategory.Other, MaterialKind.Stock), ["DA"] = (CatalogueCategory.DigitalAsset, MaterialKind.Digital),
        ["EM"] = (CatalogueCategory.EventMaterial, MaterialKind.Design),
    };
    private static readonly HashSet<string> NotMaterials = ["TK", "SI"];

    [GeneratedRegex(@"\d+")] private static partial Regex Digits();
    private static int? Int(string? v) => Digits().Match(v ?? "") is { Success: true } m && int.TryParse(m.Value, out var n) ? n : null;
    private static bool Yes(string? v) => v?.Trim().ToLowerInvariant() is "y" or "yes" or "true" or "1";
    private static string? Val(Dictionary<string, string> r, params string[] keys) => keys.Select(k => r.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    // The design team's earlier catalogue site: still has the pictures the hub's files point at but the hub doesn't hold
    public const string OldSite = "https://nordicdesign2.github.io/event-materials-catalogue";
    public static string HubPath(string path) => "cat/" + string.Join('/', path.TrimStart('/').Split('/').Select(Uri.EscapeDataString));

    // A picture from the hub's files → a link: a file on the hub, else the same file on the old catalogue site; a picture
    // kept inside the hub's file (as data) is served by this app from memory (HubPictures)
    public static string? Picture(string hub, HubSnapshot snap, string sku, int side, string? path, HubPictures.Batch? embedded)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (path.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return embedded?.Keep(sku, side, path);
        if (Uri.TryCreate(path, UriKind.Absolute, out var abs)) return abs.Scheme is "https" or "http" ? abs.AbsoluteUri : null;
        return $"{(snap.MissingFiles.Contains(path) ? OldSite : hub + "/cat")}/{HubPath(path)[4..]}";
    }

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;
    private static bool Flag(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static List<Item> Build(HubSnapshot snap, string hub, HubPictures.Batch? embedded = null)
    {
        var items = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        Item Common(Dictionary<string, string> r, CatalogueCategory cat, MaterialKind kind, bool reusable, int stock)
        {
            var sku = Val(r, "item_id", "banner_id") ?? "";
            return new(sku, Prices.Strip(r.GetValueOrDefault("name")) ?? "", cat, kind, reusable, stock)
            {
                BrandLabel = Val(r, "brand"), Section = Val(r, "section"), Format = Val(r, "format", "banner_type"), Language = Val(r, "language"),
                Currency = Regex.IsMatch(r.GetValueOrDefault("currency") ?? "", "^[A-Z]{3}$") ? r["currency"] : "GBP",
                Region = Val(r, "region"), Version = Val(r, "version", "artwork_date"), Status = Val(r, "status"),
                ImageUrl = Picture(hub, snap, sku, 1, Val(r, "thumbnail"), embedded), Image2Url = Picture(hub, snap, sku, 2, Val(r, "thumbnail_2"), embedded),
                SourceFile = Val(r, "source_file", "artwork_file", "print_file"), DesignId = Val(r, "design_id"), Edition = Val(r, "edition"),
                Pages = Int(Val(r, "pages")), Notes = Prices.Strip(Val(r, "notes")), EventCode = Val(r, "event_id"),
            };
        }
        void Add(Item i) { if (!string.IsNullOrEmpty(i.Sku) && i.Name.Length > 0) items[i.Sku] = i; }
        IEnumerable<Dictionary<string, string>> Rows(string f) => snap.Files.GetValueOrDefault(f) ?? [];

        foreach (var r in Rows("banners"))
        {
            var type = Val(r, "banner_type") ?? "";
            var artworkOnly = Regex.IsMatch(Val(r, "stored_at") ?? "", "artwork only", RegexOptions.IgnoreCase) || Regex.IsMatch(Val(r, "status") ?? "", "artwork only|not printed", RegexOptions.IgnoreCase);
            var cat = Regex.IsMatch(type, "backlit", RegexOptions.IgnoreCase) ? CatalogueCategory.BacklitBanner
                : Regex.IsMatch(type, "large|backdrop|stage", RegexOptions.IgnoreCase) ? CatalogueCategory.Backdrop
                : Regex.IsMatch(type, "table-top", RegexOptions.IgnoreCase) ? CatalogueCategory.Display : CatalogueCategory.RollUp;
            var i = Common(r, cat, MaterialKind.Stock, true, artworkOnly ? 0 : Int(Val(r, "qty_owned")) ?? 0);
            i.StoredAt = Val(r, "stored_at"); i.Format = Val(r, "banner_type");
            i.Dimensions = Regex.IsMatch(type, "roll-up", RegexOptions.IgnoreCase) ? "85 × 200 cm" : null;
            i.Notes = Prices.Strip(string.Join(" · ", new[] { Val(r, "notes"), Val(r, "action_needed") is { } a ? $"Action needed: {a}" : null }.OfType<string>())) is { Length: > 0 } n ? n : null;
            Add(i);
        }
        foreach (var r in Rows("misc"))
        {
            var consumable = Yes(Val(r, "consumable"));
            var i = Common(r, MiscCategory.GetValueOrDefault(Val(r, "section") ?? "", CatalogueCategory.Other), consumable ? MaterialKind.Consumable : MaterialKind.Stock, !consumable, Int(Val(r, "qty_owned")) ?? 0);
            i.UsualQty = Int(Val(r, "usual_qty")); i.StoredAt = Val(r, "stored_at") ?? "To confirm";
            Add(i);
        }
        foreach (var (f, cat) in new[] { ("posters", CatalogueCategory.Poster), ("brochures", CatalogueCategory.Brochure), ("pricelists", CatalogueCategory.PriceList), ("offers", CatalogueCategory.OfferForm) })
            foreach (var r in Rows(f)) Add(Common(r, cat, MaterialKind.Print, false, 0));
        foreach (var r in Rows("clinical"))
        {
            var i = Common(r, CatalogueCategory.ClinicalHandout, Yes(Val(r, "design_only")) ? MaterialKind.Design : MaterialKind.Print, false, 0);
            i.Section = Val(r, "section", "test_area");
            Add(i);
        }
        foreach (var r in Rows("digital")) Add(Common(r, CatalogueCategory.DigitalAsset, MaterialKind.Digital, false, 0));
        foreach (var r in Rows("pastevents"))
        {
            var i = Common(r, CatalogueCategory.EventMaterial, Yes(Val(r, "generic")) || Val(r, "stock_item") is not null ? MaterialKind.Print : MaterialKind.Design, false, 0);
            i.Section = Val(r, "material", "kind");
            Add(i);
        }

        if (!snap.SignedIn) return items.Values.ToList();

        // New codes made in the hub that aren't in its files yet
        var customCats = snap.MatCats.Select(c => (Id: Str(c, "id"), Name: Str(c, "name"))).Where(c => c.Id is not null).ToDictionary(c => c.Id!, c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var n in snap.NewCodes)
        {
            var code = Str(n, "id")?.Trim();
            var name = Prices.Strip(Str(n, "name"));
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(name) || items.ContainsKey(code)) continue;
            var prefix = code.Split('-')[0].ToUpperInvariant();
            if (NotMaterials.Contains(prefix)) continue;
            var (cat, kind) = Prefixes.TryGetValue(prefix, out var p) ? p : (CatalogueCategory.Other, MaterialKind.Print);
            Add(new Item(code, name, cat, kind, kind == MaterialKind.Stock, 0)
            {
                Language = Str(n, "language") is { Length: > 0 } l ? l : null, Status = "New",
                Section = customCats.GetValueOrDefault(prefix) ?? (Str(n, "cat") is { Length: > 0 } c ? c : null),
            });
        }
        // Retired or removed in the hub → out of our catalogue; replacement artwork → the picture
        foreach (var f in snap.MatFiles)
        {
            if (Str(f, "id") is not { } code || !items.TryGetValue(code, out var i)) continue;
            if (Flag(f, "retired")) { i.Active = false; i.Status = "Retired"; }
            if (Flag(f, "hidden")) i.Active = false;
            if (Uri.TryCreate(Str(f, "art"), UriKind.Absolute, out var art) && art.Scheme == "https") i.ImageUrl = art.AbsoluteUri;
        }
        // Stock counted in the hub wins over the files' "owned" figure; its location is where the stock is kept
        foreach (var s in snap.Stock)
        {
            if (Str(s, "code")?.Trim() is not { Length: > 0 } code || !items.TryGetValue(code, out var i)) continue;
            var on = Str(s, "onHand");
            if (int.TryParse(on, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) i.Stock = Math.Max(0, n);
            else if (double.TryParse(on, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) i.Stock = Math.Max(0, (int)Math.Round(d));
            if (Str(s, "location") is { Length: > 0 } loc) i.StoredAt = loc;
        }
        return items.Values.ToList();
    }
}

// Pulls the hub's catalogue into ours: adds new items, updates the fields the hub owns, takes retired / removed items
// out of the catalogue (events that already have them keep them). Stock bookings are recalculated from the new counts.
public sealed class HubCatalogueSync(AppDb db, HubPullStatus status, HubPictures pictures, ILogger<HubCatalogueSync> log)
{
    private sealed record EventRef(string Id, string Ref);

    public async Task<HubPullResult> PullAsync(HubSettings s, string? userId, bool logEvenIfUnchanged, CancellationToken token)
    {
        if (!s.On) throw new HubUnavailable("Set DESIGN_HUB_URL to the hub's address first.");
        try
        {
            var snap = await HubReader.ReadAsync(s, signIn: !status.LoginRefused, token);
            var next = pictures.Next();
            var items = HubCatalogueMerge.Build(snap, s.Url!, next);
            pictures.Swap(next);
            var result = await ApplyAsync(items, snap.SignedIn, userId, logEvenIfUnchanged, token);
            status.Done(result);
            return result;
        }
        catch (HubUnavailable ex) { status.Problem(ex.Message, ex.LoginRefused); throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogWarning(ex, "Design & Marketing Hub catalogue pull failed");
            var message = "Couldn't reach the Design & Marketing Hub. The catalogue keeps what it had.";
            status.Problem(message);
            throw new HubUnavailable(message);
        }
    }

    private async Task<HubPullResult> ApplyAsync(List<HubCatalogueMerge.Item> fresh, bool signedIn, string? userId, bool logEvenIfUnchanged, CancellationToken token)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            // Same lock as stock bookings, so nobody books against half-updated counts
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(148415, 813)", token);
            var brands = await db.Brands.AsNoTracking().ToDictionaryAsync(b => b.ShortCode, b => b.Id, token);
            var events = (await db.Database.SqlQueryRaw<EventRef>("SELECT \"id\" AS \"Id\", \"externalRef\" AS \"Ref\" FROM \"Event\" WHERE \"externalRef\" IS NOT NULL").ToListAsync(token))
                .GroupBy(e => e.Ref).ToDictionary(g => g.Key, g => g.First().Id);
            var mine = await db.CatalogueItems.ToDictionaryAsync(c => c.Sku, StringComparer.OrdinalIgnoreCase, token);
            int added = 0, updated = 0, takenOut = 0;
            foreach (var f in fresh)
            {
                if (!mine.TryGetValue(f.Sku, out var c))
                {
                    if (!f.Active) continue; // retired before we ever had it
                    c = new CatalogueItem { Sku = f.Sku };
                    db.CatalogueItems.Add(c);
                    added++;
                }
                var goesOut = c.Active && !f.Active && db.Entry(c).State != EntityState.Added;
                if (goesOut) takenOut++;
                var changed = false;
                void Set<T>(T now, T next, Action<T> put) { if (!EqualityComparer<T>.Default.Equals(now, next)) { put(next); changed = true; } }
                Set(c.Name, f.Name, v => c.Name = v);
                Set(c.Category, f.Category, v => c.Category = v);
                Set(c.Kind, f.Kind, v => c.Kind = v);
                Set(c.IsReusable, f.Reusable, v => c.IsReusable = v);
                Set(c.StockOnHand, f.Stock, v => c.StockOnHand = v);
                Set(c.Active, f.Active, v => c.Active = v);
                Set(c.BrandLabel, f.BrandLabel, v => c.BrandLabel = v);
                Set(c.BrandId, HubCatalogueMerge.BrandCode(f.BrandLabel) is { } code ? brands.GetValueOrDefault(code) : null, v => c.BrandId = v);
                Set(c.Section, f.Section, v => c.Section = v);
                Set(c.Format, f.Format, v => c.Format = v);
                Set(c.Language, f.Language, v => c.Language = v);
                Set(c.Currency, f.Currency, v => c.Currency = v);
                Set(c.Region, f.Region, v => c.Region = v);
                Set(c.Version, f.Version, v => c.Version = v);
                Set(c.CatalogueStatus, f.Status, v => c.CatalogueStatus = v);
                Set(c.StoredAt, f.StoredAt, v => c.StoredAt = v);
                Set(c.ImageUrl, f.ImageUrl, v => c.ImageUrl = v);
                Set(c.Image2Url, f.Image2Url, v => c.Image2Url = v);
                Set(c.SourceFile, f.SourceFile, v => c.SourceFile = v);
                Set(c.DesignId, f.DesignId, v => c.DesignId = v);
                Set(c.Edition, f.Edition, v => c.Edition = v);
                Set(c.Pages, f.Pages, v => c.Pages = v);
                Set(c.UsualQty, f.UsualQty, v => c.UsualQty = v);
                Set(c.Notes, f.Notes, v => c.Notes = v);
                if (f.Dimensions is not null) Set(c.Dimensions, f.Dimensions, v => c.Dimensions = v);
                if (f.EventCode is not null && events.TryGetValue(f.EventCode, out var eventId)) Set(c.MadeForEventId, eventId, v => c.MadeForEventId = v);
                if (changed && !goesOut && db.Entry(c).State != EntityState.Added) updated++;
            }
            var result = new HubPullResult(added, updated, takenOut, fresh.Count(f => f.Active), signedIn);
            if (added + updated + takenOut > 0 || logEvenIfUnchanged)
                db.Activities.Add(new Activity { UserId = userId, Action = "pulled", Entity = "CatalogueItem", Summary = result.Summary });
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return result;
        });
    }
}

// Pictures the hub keeps inside its catalogue files (as data, not as files): held in memory and served at
// /catalogue/hub-picture/{code}/{side}, so catalogue pages stay small. The link carries a fingerprint, so a changed
// picture gets a new link. Refilled by every pull; after a restart the first request reads the hub's files again.
public sealed class HubPictures
{
    public sealed record Picture(string ContentType, byte[] Bytes);
    private volatile Dictionary<string, Picture> current = [];
    private readonly SemaphoreSlim refill = new(1, 1);
    public bool Empty => current.Count == 0;

    public sealed class Batch
    {
        internal readonly Dictionary<string, Picture> All = new(StringComparer.OrdinalIgnoreCase);
        public string? Keep(string sku, int side, string dataUri)
        {
            var m = Regex.Match(dataUri, @"^data:(image/(?:jpeg|png|webp|gif));base64,(.+)$", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (!m.Success || sku.Length == 0) return null;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(m.Groups[2].Value.Trim()); } catch (FormatException) { return null; }
            All[$"{sku}/{side}"] = new(m.Groups[1].Value.ToLowerInvariant(), bytes);
            return $"{Prefix}{Uri.EscapeDataString(sku)}/{side}?v={Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))[..10].ToLowerInvariant()}";
        }
    }

    public const string Prefix = "/catalogue/hub-picture/";
    public Batch Next() => new();
    public void Swap(Batch b) => current = b.All;
    public Picture? Get(string sku, int side) => current.GetValueOrDefault($"{sku}/{side}");

    // A picture link the catalogue can show: a web link, or one of these
    public static string? Src(string? url) => url is not null && url.StartsWith(Prefix, StringComparison.Ordinal) ? url : Records.SimpleForm.WebLink(url);

    // After a restart, before the first pull: read the hub's files once to fill the pictures
    public async Task FillAsync(HubSettings s, CancellationToken token)
    {
        if (!Empty || !s.On) return;
        await refill.WaitAsync(token);
        try
        {
            if (!Empty) return;
            var b = Next();
            HubCatalogueMerge.Build(await HubReader.ReadAsync(s, signIn: false, token), s.Url!, b);
            Swap(b);
        }
        finally { refill.Release(); }
    }
}

// Pulls on start and then every DESIGN_HUB_PULL_MINUTES (default 30) while DESIGN_HUB_URL is set
public sealed class HubCataloguePuller(IServiceScopeFactory scopes, ILogger<HubCataloguePuller> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var s = HubSettings.FromEnvironment();
        if (!s.On) return;
        try { await Task.Delay(TimeSpan.FromSeconds(15), stop); } catch (TaskCanceledException) { return; }
        using var timer = new PeriodicTimer(s.Every);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var r = await scope.ServiceProvider.GetRequiredService<HubCatalogueSync>().PullAsync(s, null, false, stop);
                log.LogInformation("{Summary}", r.Summary);
            }
            catch (HubUnavailable ex) { log.LogWarning("Design & Marketing Hub: {Message}", ex.Message); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogError(ex, "Design & Marketing Hub catalogue pull failed"); }
        } while (await WaitAsync(timer, stop));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer t, CancellationToken stop)
    {
        try { return await t.WaitForNextTickAsync(stop); } catch (OperationCanceledException) { return false; }
    }
}
