using NordicEvents.Web.Data;
using NordicEvents.Web.Services.Offers;
using Xunit;

namespace NordicEvents.Tests;

// Offer sheets: pack prices, bundle saving, money format, what a save keeps
public class OfferSheetTests
{
    [Fact] public void PackPricesComeFromThePractitionerPriceUnlessOverridden()
    {
        var c = new OfferSheetContent { Pct1 = 10, Pct2 = 20 };
        var p = new OfferPackage { PractitionerPrice = 412 };
        Assert.Equal(371m, c.TierPrice(p, 1)); // 370.8 → 371
        Assert.Equal(330m, c.TierPrice(p, 2)); // 329.6 → 330
        p.Price1 = 365;
        Assert.Equal(365m, c.TierPrice(p, 1));
        Assert.Null(c.TierPrice(new OfferPackage(), 1));
    }

    [Fact] public void BundleSavesAgainstTheEventPricesAddedUp()
    {
        var c = new OfferSheetContent { BundlePrice = 310, Tests = [new() { EventPrice = 159, RegularPrice = 199 }, new() { EventPrice = 159, RegularPrice = 199 }, new() { EventPrice = 179, RegularPrice = 249 }] };
        Assert.Equal(187m, c.BundleSaving);
        Assert.Equal(647m, c.RegularTotal);
    }

    [Theory]
    [InlineData("EUR", 1855, "1,855€")]
    [InlineData("GBP", 50, "£50")]
    [InlineData("DKK", 450, "450 DKK")]
    public void MoneyLooksLikeThePrintedSheets(string currency, int amount, string shown) =>
        Assert.Equal(shown, new OfferSheetContent { Currency = currency }.Money(amount));

    [Fact] public void SavingDropsEmptyRowsAndUnsafeLinks()
    {
        var c = new OfferSheetContent
        {
            Currency = "XYZ", PayLink = "http://example.org/pay", Pct2 = 500,
            Packages = [new() { Name = "DNA Complete", PractitionerPrice = 400 }, new()],
            HowItWorks = ["One\nTwo\n\n"],
        }.Clean();
        Assert.Equal("EUR", c.Currency);
        Assert.Null(c.PayLink);
        Assert.Equal(90, c.Pct2);
        Assert.Single(c.Packages);
        Assert.Equal(["One", "Two"], c.HowItWorks);
        Assert.Equal("https://example.org/pay", new OfferSheetContent { PayLink = "https://example.org/pay" }.Clean().PayLink);
    }

    [Fact] public void TemplatesUseTheEventCurrencyAndTheDesignTeamsNames()
    {
        var e = new Event { Name = "Test", Currency = "GBP" };
        var packages = OfferTemplates.Create(OfferKinds.Packages, e);
        Assert.Equal("GBP", packages.Currency);
        Assert.Contains(packages.Packages, p => p.Name == "Gut-Brain Axis Complete" && p.Contents == "DNA Mind + DNA Gut + GI-MAP");
        var genetic = OfferTemplates.Create(OfferKinds.Genetic, e);
        Assert.Equal(["DNA Mind", "DNA Gut", "DNA Core"], genetic.Tests.Select(t => t.Name));
        Assert.Equal(10, genetic.AddOns.Count);
    }

    [Fact] public void SupplementFootnoteFillsFromTheEvent()
    {
        var e = new Event { Name = "Nordic Conference Copenhagen", Country = "Denmark", VatRate = 0.25m, StockDiscount = 0.30m };
        var c = OfferTemplates.Create(OfferKinds.Supplements, e);
        Assert.Equal("*Incl. 25% Danish VAT. Event prices are 30% off RRP and valid at the Nordic Conference Copenhagen only.", SupplementRows.Footnote(c.Footnote, e, 70));
        Assert.Equal("Event prices for all 70 products are listed below.", SupplementRows.Footnote(c.Intro, e, 70));
        Assert.Equal(["Nordic Health", "Functional Future"], c.LeadManufacturers);
    }

    [Fact] public void ProductOffersTakeTheDiscountUnlessAPriceIsTyped()
    {
        var c = new OfferSheetContent { Discount = 15 };
        Assert.Equal(28.05m, c.EventPrice(33m, new OfferItem { ProductId = "a" }));
        Assert.Equal(25m, c.EventPrice(33m, new OfferItem { ProductId = "a", Price = 25m }));
        Assert.Equal(0.85m, new OfferSheetContent { Discount = 15 }.EventPrice(1m, new()));
    }

    [Fact] public void ProductOffersCleanKeepsEachProductOnceAndCapsTheDiscount()
    {
        var c = new OfferSheetContent
        {
            Discount = 120,
            Items = [new() { ProductId = "p1", Price = 10.555m }, new() { ProductId = "p1", Price = 3 }, new() { ProductId = " " }, new() { ProductId = "p2", Price = -4 }],
        }.Clean();
        Assert.Equal(90, c.Discount);
        Assert.Equal(["p1", "p2"], c.Items.Select(i => i.ProductId));
        Assert.Equal(10.56m, c.Items[0].Price);
        Assert.Equal(0m, c.Items[1].Price);
    }

    [Fact] public void ProductOffersStartFromTheEventDiscountAndFillTheirText()
    {
        var e = new Event { Name = "Nordic Conference Copenhagen", Currency = "EUR", StockDiscount = 0.30m };
        var c = OfferTemplates.Create(OfferKinds.Products, e);
        Assert.Equal(30, c.Discount);
        Assert.Empty(c.Items);
        Assert.Equal("12 products at 30% off the standard price.", ProductRows.Fill(c.Intro, c, e, 12));
        Assert.Equal("*Prices exclude VAT. Event prices are valid at the Nordic Conference Copenhagen only.", ProductRows.Fill(c.Footnote, c, e, 12));
        Assert.Equal(15, OfferTemplates.Create(OfferKinds.Products, new Event { Name = "X" }).Discount);
    }

    [Fact] public void ProductOffersListLeadCompaniesFirstThenAToZ()
    {
        ProductRows.Row R(string company, string product) => new("id", company, product, null, null, 10, 9, "EUR", false);
        var rows = ProductRows.Order([R("Arctic Pure", "B"), R("Nordic Health", "Z"), R("Arctic Pure", "A"), R("Baltic", "C")], ["Nordic Health"]);
        Assert.Equal(["Nordic Health/Z", "Arctic Pure/A", "Arctic Pure/B", "Baltic/C"], rows.Select(r => $"{r.Company}/{r.Product}"));
    }
}
