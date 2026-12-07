using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Services.Offers;

// The offer sheet designs the team prints for events:
// - PRODUCTS: an A4 list of products picked from the Products list (standard VMS price before VAT, less the sheet's discount)
// - PACKAGES: "Special Delegate Test Offers" A3 poster + A4 "Pricing & order form" (buy 5 / buy 10 of a test package)
// - GENETIC:  "Genetic Test Special Offers" A4 flyer + A4 order sheet (single tests, all-3 bundle, value add-ons)
// Each event makes its own copy from a template and edits it. Demo prices are made up (project rule: no real prices).
public static class OfferKinds
{
    public const string Products = "PRODUCTS";
    public const string Packages = "PACKAGES";
    public const string Genetic = "GENETIC";
    public const string Supplements = "SUPPLEMENTS";
    public static readonly (string Kind, string Name, string What)[] All =
    [
        (Products, "Product offers", "A4 list of products you pick from the Products list: standard price and event price after your discount, before VAT"),
        (Packages, "Test package offers", "A3 poster + A4 order form: packs of 5 or 10 of the same test package at a discount"),
        (Genetic, "Genetic test special offers", "A4 flyer + A4 order sheet: single genetic tests, an all-3 bundle and value add-ons"),
        (Supplements, "Supplement special offers", "A4 list of every supplement for sale at the event: RRP and event price, filled in from the event's stock"),
    ];
    public static string Name(string kind) => All.FirstOrDefault(k => k.Kind == kind).Name ?? "Offer sheet";
}

public sealed class OfferSheetContent
{
    public string Currency { get; set; } = "EUR";
    public string? Heading { get; set; }
    public string? HeadingLight { get; set; }
    public string? Intro { get; set; }
    public string? Condition { get; set; }          // GENETIC: the pill top right
    public string? OffersUntil { get; set; }        // empty = "Offers available until <last day of the event>"
    public string? CallToAction { get; set; }       // poster / flyer
    public string? FormHeading { get; set; }
    public string? FormCallToAction { get; set; }
    public string? PayLink { get; set; }            // https link printed as a QR code
    public string? PayText { get; set; }
    public string? PaymentNote { get; set; }
    public string? Validity { get; set; }
    public List<string> HowItWorks { get; set; } = [];
    public List<string> FormFields { get; set; } = [];
    public List<string> Footnotes { get; set; } = [];

    // PACKAGES
    public int Qty1 { get; set; } = 5;
    public int Pct1 { get; set; } = 10;
    public int Qty2 { get; set; } = 10;
    public int Pct2 { get; set; } = 20;
    public List<OfferPackage> Packages { get; set; } = [];

    // GENETIC
    public List<OfferTest> Tests { get; set; } = [];
    public string? BundleLabel { get; set; }
    public decimal? BundlePrice { get; set; }
    public string? BundleNote { get; set; }
    public string? Training { get; set; }
    public string? MoreLine { get; set; }

    // SUPPLEMENTS: the rows come live from the event's "Supplements at the event"; these set the words around them
    public string? OrderTitle { get; set; }         // "Scan to order supplements"
    public string? OrderTitleBold { get; set; }     // "here at the event"
    public string? Footnote { get; set; }           // {vat} {pct} {country} {event} fill themselves in
    public List<string> LeadManufacturers { get; set; } = []; // listed first, in this order; the rest A-Z

    // PRODUCTS: picked from the Products list. Event price = the product's standard price less Discount %, unless a price is typed
    public int Discount { get; set; } = 15;
    public List<OfferItem> Items { get; set; } = [];
    // PRODUCTS made from the event's offers (Pricing & orders tab): the rows and event prices come live from those
    // offers, so nothing is entered twice. Items and Discount are not used.
    public bool FromEvent { get; set; }

    // Both: PACKAGES uses Name, Note, Price (per test); GENETIC uses Name, Single, AddOn, Regular, Mark
    public List<OfferAddOn> AddOns { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static OfferSheetContent Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<OfferSheetContent>(json, Json) ?? new(); } catch (JsonException) { return new(); }
    }
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    // Per-test price for a tier: the override, else the practitioner price less the tier's discount, to the whole unit
    public decimal? TierPrice(OfferPackage p, int tier)
    {
        var over = tier == 1 ? p.Price1 : p.Price2;
        if (over is not null) return over;
        if (p.PractitionerPrice is not { } price) return null;
        var pct = tier == 1 ? Pct1 : Pct2;
        return Math.Round(price * (100 - pct) / 100m, 0, MidpointRounding.AwayFromZero);
    }

    // The all-tests bundle saves this much against the event prices added up
    // A picked product's event price: the typed price, else the standard price less the discount, to the cent
    public decimal EventPrice(decimal standard, OfferItem item) =>
        item.Price ?? Math.Round(standard * (100 - Discount) / 100m, 2, MidpointRounding.AwayFromZero);

    public decimal? BundleSaving => BundlePrice is { } b && Tests.Count > 0 && Tests.All(t => t.EventPrice is not null) ? Tests.Sum(t => t.EventPrice!.Value) - b : null;
    public decimal? RegularTotal => Tests.Count > 0 && Tests.All(t => t.RegularPrice is not null) ? Tests.Sum(t => t.RegularPrice!.Value) : null;

    public OfferSheetContent Clean()
    {
        static string? T(string? s, int max = 2000) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(max, s.Trim().Length)];
        static decimal? M(decimal? v) => v is null ? null : Math.Clamp(Math.Round(v.Value, 2), 0, 1_000_000);
        static List<string> Lines(IEnumerable<string>? xs, int max = 20) => (xs ?? []).SelectMany(x => (x ?? "").Split('\n')).Select(x => T(x, 400)).OfType<string>().Take(max).ToList();
        var c = new OfferSheetContent
        {
            Currency = Currencies.Contains(Currency) ? Currency : "EUR",
            Heading = T(Heading, 80), HeadingLight = T(HeadingLight, 80), Intro = T(Intro, 600), Condition = T(Condition, 300), OffersUntil = T(OffersUntil, 120),
            CallToAction = T(CallToAction, 200), FormHeading = T(FormHeading, 80), FormCallToAction = T(FormCallToAction, 200),
            PayLink = Uri.TryCreate(PayLink?.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo) ? u.AbsoluteUri : null,
            PayText = T(PayText, 300), PaymentNote = T(PaymentNote, 200), Validity = T(Validity, 120),
            HowItWorks = Lines(HowItWorks), FormFields = Lines(FormFields), Footnotes = Lines(Footnotes),
            OrderTitle = T(OrderTitle, 120), OrderTitleBold = T(OrderTitleBold, 120), Footnote = T(Footnote, 400), LeadManufacturers = Lines(LeadManufacturers, 30),
            Discount = FromEvent ? 0 : Math.Clamp(Discount, 0, 90), FromEvent = FromEvent,
            Items = FromEvent ? [] : Items.Where(i => T(i.ProductId, 64) is not null).DistinctBy(i => i.ProductId!.Trim()).Take(500)
                .Select(i => new OfferItem { ProductId = i.ProductId!.Trim(), Price = M(i.Price) }).ToList(),
            Qty1 = Math.Clamp(Qty1, 1, 1000), Pct1 = Math.Clamp(Pct1, 0, 90), Qty2 = Math.Clamp(Qty2, 1, 1000), Pct2 = Math.Clamp(Pct2, 0, 90),
            Packages = Packages.Where(p => T(p.Name) is not null).Take(30).Select(p => new OfferPackage
            {
                Name = T(p.Name, 120), Contents = T(p.Contents, 200), PatientPrice = M(p.PatientPrice), PractitionerPrice = M(p.PractitionerPrice),
                Price1 = M(p.Price1), Price2 = M(p.Price2), Starred = p.Starred,
            }).ToList(),
            Tests = Tests.Where(t => T(t.Name) is not null).Take(10).Select(t => new OfferTest { Name = T(t.Name, 80), Tag = T(t.Tag, 40), Mark = T(t.Mark, 4), EventPrice = M(t.EventPrice), RegularPrice = M(t.RegularPrice) }).ToList(),
            BundleLabel = T(BundleLabel, 60), BundlePrice = M(BundlePrice), BundleNote = T(BundleNote, 200), Training = T(Training, 300), MoreLine = T(MoreLine, 160),
            AddOns = AddOns.Where(a => T(a.Name) is not null).Take(30).Select(a => new OfferAddOn
            {
                Name = T(a.Name, 80), Note = T(a.Note, 160), Mark = T(a.Mark, 4), Price = M(a.Price), Single = M(a.Single), AddOn = M(a.AddOn), Regular = M(a.Regular),
            }).ToList(),
        };
        return c;
    }

    public static readonly string[] Currencies = ["EUR", "GBP", "DKK", "SEK", "NOK", "CHF", "USD"];

    // 371€ · £371 · 1,855 DKK (whole numbers without decimals, as the printed sheets)
    public string Money(decimal? v)
    {
        if (v is null) return "—";
        var n = v.Value == Math.Round(v.Value) ? v.Value.ToString("#,0", CultureInfo.InvariantCulture) : v.Value.ToString("#,0.00", CultureInfo.InvariantCulture);
        return Currency switch { "EUR" => $"{n}€", "GBP" => $"£{n}", "USD" => $"${n}", _ => $"{n} {Currency}" };
    }
    public string Symbol => Currency switch { "EUR" => "€", "GBP" => "£", "USD" => "$", _ => Currency };
    public string CurrencyName => Currency switch { "EUR" => "euro", "GBP" => "pounds", "DKK" => "Danish kroner", "SEK" => "Swedish kronor", "NOK" => "Norwegian kroner", "CHF" => "Swiss francs", "USD" => "US dollars", _ => Currency };

    // {qty1} {pct1} {qty2} {pct2} {currency} in the text
    public string? Fill(string? text) => text?.Replace("{qty1}", Qty1.ToString()).Replace("{pct1}", Pct1.ToString())
        .Replace("{qty2}", Qty2.ToString()).Replace("{pct2}", Pct2.ToString()).Replace("{currency}", CurrencyName).Replace("{code}", Currency);
}

public sealed class OfferPackage
{
    public string? Name { get; set; }
    public string? Contents { get; set; }
    public decimal? PatientPrice { get; set; }
    public decimal? PractitionerPrice { get; set; }
    public decimal? Price1 { get; set; }
    public decimal? Price2 { get; set; }
    public bool Starred { get; set; }
}
public sealed class OfferItem { public string? ProductId { get; set; } public decimal? Price { get; set; } }
public sealed class OfferTest { public string? Name { get; set; } public string? Tag { get; set; } public string? Mark { get; set; } public decimal? EventPrice { get; set; } public decimal? RegularPrice { get; set; } }
public sealed class OfferAddOn
{
    public string? Name { get; set; }
    public string? Note { get; set; }
    public string? Mark { get; set; }
    public decimal? Price { get; set; }
    public decimal? Single { get; set; }
    public decimal? AddOn { get; set; }
    public decimal? Regular { get; set; }
}

public static class OfferTemplates
{
    // A product list filled in from the event's offers: event prices as set on Pricing & orders, so no single discount
    public static OfferSheetContent FromEventOffers(Event e)
    {
        var c = Products(OfferSheetContent.Currencies.Contains(e.Currency) ? e.Currency : "EUR", e);
        c.FromEvent = true;
        c.Discount = 0;
        c.Intro = "{count} products at special event prices.";
        return c;
    }

    public static OfferSheetContent Create(string kind, Event e)
    {
        var currency = OfferSheetContent.Currencies.Contains(e.Currency) ? e.Currency : "EUR";
        return kind switch
        {
            OfferKinds.Products => Products(currency, e), OfferKinds.Genetic => Genetic(currency),
            OfferKinds.Supplements => Supplements(currency), _ => Packages(currency),
        };
    }

    // Starts with no products: they are ticked on the editor's Products step. The discount starts at the event's stock discount.
    private static OfferSheetContent Products(string currency, Event e) => new()
    {
        Currency = currency,
        HeadingLight = "Event", Heading = "Special Offers!",
        OrderTitle = "Scan to order", OrderTitleBold = "here at the event",
        Intro = "{count} products at {pct}% off the standard price.",
        Footnote = "*Prices exclude VAT. Event prices are valid at the {event} only.",
        Validity = "Offers only valid during this event",
        Discount = e.StockDiscount is { } d and > 0 and < 0.9m ? (int)Math.Round(d * 100) : 15,
    };

    // "View All Supplements / Special Offers!": the wording of the design team's sheet; the products and prices are the event's own
    private static OfferSheetContent Supplements(string currency) => new()
    {
        Currency = currency,
        HeadingLight = "View All Supplements", Heading = "Special Offers!",
        OrderTitle = "Scan to order supplements", OrderTitleBold = "here at the event",
        Intro = "Event prices for all {count} products are listed below.",
        Footnote = "*Incl. {vat}% {country} VAT. Event prices are {pct}% off RRP and valid at the {event} only.",
        LeadManufacturers = ["Nordic Health", "Functional Future"],
    };

    // Package names and contents from the design team's sheet; prices are demo figures
    private static OfferSheetContent Packages(string currency) => new()
    {
        Currency = currency,
        Heading = "Special Delegate", HeadingLight = "Test Offers",
        Intro = "Exclusive event pricing: order a pack of {qty1} or {qty2} of the same test package and save {pct1}% or {pct2}% on the usual practitioner price. Prices in {currency}.",
        CallToAction = "Speak to our team at the stand to place your order",
        FormHeading = "Pricing & order form",
        FormCallToAction = "Speak to our team to place your order & pay",
        PayText = "Scan QR code to pay in {code}. Please also fill in the order sheet for our records",
        PaymentNote = "Payment must be received by the end of the event",
        Validity = "Offers only valid during this event.",
        HowItWorks =
        [
            "Offers are sold only in packs of {qty1} or {qty2} of the same test package.",
            "Your pack is added to your Nordic VMS / dnalife VMS practitioner account and stored in your Vault.",
            "When you order for a patient, you'll be offered a test from your Vault. Order the package exactly as purchased – tests in a package can't be ordered separately.",
            "Packs must be used within one year of purchase.",
            "Return shipping is charged per sample when you use a test from your Vault.",
        ],
        FormFields = ["Name", "Email", "Phone number", "Last 4 digits of card you used for payment", "Staff name"],
        Packages =
        [
            new() { Name = "DNA Complete", Contents = "DNA Core + DNA Mind + DNA Gut + DNA Hormones", PatientPrice = 470, PractitionerPrice = 400 },
            new() { Name = "Gut-Brain Insights", Contents = "DNA Mind + DNA Gut", PatientPrice = 340, PractitionerPrice = 290 },
            new() { Name = "Gut-Brain Axis Complete", Contents = "DNA Mind + DNA Gut + GI-MAP", PatientPrice = 660, PractitionerPrice = 560, Starred = true },
            new() { Name = "Gut Insights Complete", Contents = "DNA Gut + GI-MAP", PatientPrice = 550, PractitionerPrice = 470, Starred = true },
            new() { Name = "Hormone Insights Complete", Contents = "DNA Hormones + DUTCH Complete", PatientPrice = 500, PractitionerPrice = 425 },
            new() { Name = "Brain & Metabolic Insights", Contents = "DNA Mind + Organic Acids (OAp)", PatientPrice = 500, PractitionerPrice = 425 },
            new() { Name = "Women's Health Insights", Contents = "DNA Hormones + DUTCH Complete + Vaginal Microbiome", PatientPrice = 780, PractitionerPrice = 665 },
            new() { Name = "Early Life Gut Insights", Contents = "ALBA Infant & Child Gut Microbiome + DNA Gut", PatientPrice = 510, PractitionerPrice = 435 },
        ],
        AddOns = [new() { Name = "*Zonulin add-on", Note = "(to selected panels that include GI-MAP)", Price = 35 }],
    };

    private static OfferSheetContent Genetic(string currency) => new()
    {
        Currency = currency,
        Heading = "Special Offers!", HeadingLight = "Genetic Test",
        Condition = "To receive these special offers, sample MUST be completed & returned during this event.",
        CallToAction = "Speak to our team to place your order today.",
        FormHeading = "Special Offers",
        PayText = "Scan QR code to pay in {code}. Please also fill in all the details above for our records",
        Validity = "Offers only valid during this event",
        Tests =
        [
            new() { Name = "DNA Mind", Tag = "New & updated", Mark = "*", EventPrice = 159, RegularPrice = 199 },
            new() { Name = "DNA Gut", EventPrice = 159, RegularPrice = 199 },
            new() { Name = "DNA Core", EventPrice = 179, RegularPrice = 249 },
        ],
        BundleLabel = "All 3 tests", BundlePrice = 310, BundleNote = "(on the combined special price of the individual tests)",
        Training = "Online training for clinicians, where available, included FREE with the tests you order.",
        MoreLine = "Further discounts when you add on other tests",
        AddOns =
        [
            new() { Name = "DNA Hormones", Single = 95, AddOn = 45, Regular = 145 },
            new() { Name = "GrowBaby", Single = 95, AddOn = 45, Regular = 145 },
            new() { Name = "DNA Health", Mark = "**", Single = 115, AddOn = 45, Regular = 180 },
            new() { Name = "DNA Diet", Mark = "**", Single = 95, AddOn = 45, Regular = 145 },
            new() { Name = "DNA Sport", Mark = "**", Single = 95, AddOn = 55, Regular = 145 },
            new() { Name = "DNA Skin", Single = 95, AddOn = 45, Regular = 145 },
            new() { Name = "DNA Smile", Single = 95, AddOn = 45, Regular = 145 },
            new() { Name = "DNA Pain", Single = 95, AddOn = 45, Regular = 145 },
            new() { Name = "DNA Risk", Single = 125, AddOn = 65, Regular = 180 },
            new() { Name = "MedCheck", Single = 125, AddOn = 65, Regular = 280 },
        ],
        Footnotes =
        [
            "* Kindly note that the DNA Mind report is due for release [date]. Any other reports that you order will be released as they are ready. 90% of reports are released within 4 days of the sample being received by our laboratory!",
            "** These tests are included in DNA Core.",
        ],
        FormFields = ["My practitioner type is", "Name", "Address", "DOB", "Sex", "Email", "Phone number", "Sample collection date (DD/MM/YY)", "Time of collection", "Last 4 digits of card you used for payment", "Staff name"],
    };
}
