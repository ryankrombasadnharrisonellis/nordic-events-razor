using System.Text.RegularExpressions;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;

namespace NordicEvents.Web.Services;

// The catalogue's sections, kinds of item and stock wording (the Node app's client/src/lib/materials.jsx and the
// NEW_ITEM_TYPES / parseDetails rules in server/routes/materials.js).
public static class CatalogueRules
{
    private static readonly CatalogueCategory[] Stands = [CatalogueCategory.Display, CatalogueCategory.TableCloth, CatalogueCategory.Sample, CatalogueCategory.Merchandise, CatalogueCategory.Stationery, CatalogueCategory.Other, CatalogueCategory.AvEquipment, CatalogueCategory.Furniture];

    // Catalogue tabs, in the order the events team thinks about them (from the design team's catalogue)
    public sealed record Tab(string Key, string Title, Func<CatalogueItem, bool> Has);
    public static readonly Tab[] Tabs =
    [
        new("banners", "Roll-up banners", i => i.Category == CatalogueCategory.RollUp),
        new("large", "Backlit & large banners", i => i.Category is CatalogueCategory.BacklitBanner or CatalogueCategory.Backdrop && i.Sku.StartsWith("BN-")),
        new("stands", "Stands & extras", i => Stands.Contains(i.Category) && i.Sku.StartsWith("MI-")),
        new("posters", "Posters", i => i.Category == CatalogueCategory.Poster),
        new("brochures", "Brochures & flyers", i => i.Category == CatalogueCategory.Brochure),
        new("clinical", "Clinical handouts", i => i.Category == CatalogueCategory.ClinicalHandout),
        new("pricelists", "Price lists", i => i.Category == CatalogueCategory.PriceList),
        new("offers", "Special offer forms", i => i.Category == CatalogueCategory.OfferForm),
        new("digital", "Digital assets", i => i.Category == CatalogueCategory.DigitalAsset),
        new("made", "Made for each event", i => i.Category == CatalogueCategory.EventMaterial && i.Kind == MaterialKind.Design),
        new("past", "From past events", i => i.Category == CatalogueCategory.EventMaterial),
        new("equipment", "Boxes & equipment", i => !Regex.IsMatch(i.Sku, "^(BN|MI|PO|BR|CL|PL|SO|DA|EM)-")),
    ];
    public static Tab TabOf(string? key) => Tabs.FirstOrDefault(t => t.Key == key) ?? Tabs[0];

    // What a new item can be: its category, code prefix and usual kind, and the tab it lands on
    public sealed record NewType(string Key, string Label, string Tab, CatalogueCategory Category, string Prefix, MaterialKind Kind);
    public static readonly NewType[] NewTypes =
    [
        new("banners", "Roll-up banner", "banners", CatalogueCategory.RollUp, "BN", MaterialKind.Stock),
        new("large", "Backlit or large banner", "large", CatalogueCategory.BacklitBanner, "BN", MaterialKind.Stock),
        new("stands", "Stand, display or furniture", "stands", CatalogueCategory.Display, "MI", MaterialKind.Stock),
        new("supplies", "Supplies (pens, tape, cups…)", "stands", CatalogueCategory.Stationery, "MI", MaterialKind.Consumable),
        new("posters", "Poster", "posters", CatalogueCategory.Poster, "PO", MaterialKind.Print),
        new("brochures", "Brochure or flyer", "brochures", CatalogueCategory.Brochure, "BR", MaterialKind.Print),
        new("clinical", "Clinical handout", "clinical", CatalogueCategory.ClinicalHandout, "CL", MaterialKind.Print),
        new("pricelists", "Price list", "pricelists", CatalogueCategory.PriceList, "PL", MaterialKind.Print),
        new("offers", "Special offer form", "offers", CatalogueCategory.OfferForm, "SO", MaterialKind.Print),
        new("digital", "Digital asset (screen graphic, video…)", "digital", CatalogueCategory.DigitalAsset, "DA", MaterialKind.Digital),
        new("made", "Made for each event (badges, certificates…)", "made", CatalogueCategory.EventMaterial, "EM", MaterialKind.Design),
        new("equipment", "Box, case or equipment", "equipment", CatalogueCategory.Other, "EQ", MaterialKind.Stock),
    ];

    public static readonly Opt[] KindChoices =
    [
        new("STOCK", "Comes back - we keep and reuse it"), new("CONSUMABLE", "Used up at events"), new("PRINT", "Printed for each event"),
        new("DESIGN", "The design team makes it for each event"), new("DIGITAL", "Digital - nothing to pack"),
    ];

    // How an item behaves on an event's list: pill text and CSS class
    public static (string Text, string Css) KindPill(MaterialKind k) => k switch
    {
        MaterialKind.Stock => ("Comes back", "stock"),
        MaterialKind.Consumable => ("Used up", "consumable"),
        MaterialKind.Print => ("Print per event", "print"),
        MaterialKind.Design => ("Design team makes it", "design"),
        _ => ("Digital - nothing to pack", "digital"),
    };

    public static readonly string[] Places = ["UK office", "Denmark", "Copenhagen HQ store", "Germany (partner office)", "Dubai", "Canada", "Spain", "Finland", "Portugal"];

    // Stands & extras mostly haven't been counted yet in the source data
    public static bool NotCounted(CatalogueItem i) => i.Kind is not (MaterialKind.Print or MaterialKind.Design or MaterialKind.Digital)
        && (i.CatalogueStatus == "Count needed" || (i.StockOnHand == 0 && i.StoredAt == "To confirm"));

    public static string? StockText(CatalogueItem i, int @out, int booked)
    {
        if (i.Kind is not (MaterialKind.Stock or MaterialKind.Consumable)) return null;
        if (NotCounted(i)) return "Stock not counted yet";
        if (Regex.IsMatch(i.StoredAt ?? "", "artwork only", RegexOptions.IgnoreCase)) return "Artwork only - not printed";
        var parts = new List<string> { $"{i.StockOnHand} owned" };
        if (@out > 0) parts.Add($"{@out} out at events");
        if (booked > 0) parts.Add($"{booked} booked");
        return string.Join(" · ", parts);
    }

    // "Only 1 free for these dates - also on X" when more are wanted than are free
    public static string? ClashText(MaterialBookings.Availability? a, int wanted)
    {
        if (a is null || a.Owned == 0 || wanted <= a.Free) return null;
        return $"Only {a.Free} free for these dates{(a.Holders.Count > 0 ? $" - also on {string.Join(", ", a.Holders.Select(h => h.Name))}" : "")}";
    }

    public static int DefaultQty(CatalogueItem i) => i.Kind == MaterialKind.Digital ? 1 : i.UsualQty ?? (i.Kind is MaterialKind.Print or MaterialKind.Design ? 50 : 1);

    // Offer forms and price lists are made per currency
    public static bool ShowsCurrency(CatalogueItem i) => i.Currency != "GBP" || i.Category is CatalogueCategory.OfferForm or CatalogueCategory.PriceList;
}
