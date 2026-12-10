using System.Text.Json;
using NordicEvents.Web.Data;
using NordicEvents.Web.Services.DesignHub;

namespace NordicEvents.Tests;

// Pulling the catalogue from the Design & Marketing Hub (Services/DesignHub)
public class HubCatalogueTests
{
    private const string Hub = "https://hub.example";

    private static HubSnapshot Snap(bool signedIn = false)
    {
        var s = new HubSnapshot { SignedIn = signedIn };
        s.Files["banners"] = Csv.Read("banner_id,name,brand,section,language,stored_at,banner_type,qty_owned,status,action_needed,thumbnail,notes\n" +
            "BN-001,dnalife roll-up,dnalife,Genetic tests,English,UK office,Roll-up,2,In use,,images/banners/BN-001.jpg,\n" +
            "BN-002,Old banner,Nordic Labs,,English,Artwork only,Backlit,3,Artwork only,Reprint,\"data:image/jpeg;base64,AAAA\",\"Was used, twice\"\n");
        s.Files["brochures"] = Csv.Read("item_id,name,brand,language,thumbnail\nBR-001,Practitioner pack (€299),dnalife,English,images/brochures/BR 001.jpg\n");
        return s;
    }

    private static List<JsonElement> Json(string array) => JsonDocument.Parse(array).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();

    [Fact] public void ReadsQuotedCsvFields()
    {
        var rows = Csv.Read("﻿a,b\n\"x, y\",\"say \"\"hi\"\"\nthere\"\r\n\n1,2");
        Assert.Equal(2, rows.Count);
        Assert.Equal("x, y", rows[0]["a"]);
        Assert.Equal("say \"hi\"\nthere", rows[0]["b"]);
        Assert.Equal("2", rows[1]["b"]);
    }

    [Fact] public void StripsPrices()
    {
        Assert.Equal("Practitioner pack", Prices.Strip("Practitioner pack (€299)"));
        Assert.Equal("Now [price] per test", Prices.Strip("Now £325 per test"));
        Assert.Equal("Save on DNA Core", Prices.Strip("Save worth on DNA Core"));
    }

    [Fact] public void FilesOnlyGiveItemsPicturesAndOwnedCounts()
    {
        var items = HubCatalogueMerge.Build(Snap(), Hub).ToDictionary(i => i.Sku);
        var bn = items["BN-001"];
        Assert.Equal(CatalogueCategory.RollUp, bn.Category);
        Assert.Equal(MaterialKind.Stock, bn.Kind);
        Assert.Equal(2, bn.Stock);
        Assert.Equal("UK office", bn.StoredAt);
        Assert.Equal("https://hub.example/cat/images/banners/BN-001.jpg", bn.ImageUrl);
        var old = items["BN-002"];
        Assert.Equal(CatalogueCategory.BacklitBanner, old.Category);
        Assert.Equal(0, old.Stock); // artwork only: nothing printed
        Assert.Null(old.ImageUrl); // pictures pasted in as data are skipped
        Assert.Equal("Was used, twice · Action needed: Reprint", old.Notes);
        var br = items["BR-001"];
        Assert.Equal("Practitioner pack", br.Name);
        Assert.Equal(MaterialKind.Print, br.Kind);
        Assert.Equal("https://hub.example/cat/images/brochures/BR%20001.jpg", br.ImageUrl);
    }

    [Fact] public void SignedInAddsCountsNewCodesAndRetirements()
    {
        var s = Snap(signedIn: true);
        s.Stock = Json("""[{"code":"BN-001","onHand":"5","location":"Denmark"},{"code":"BR-001","onHand":""},{"code":"ZZ-9","onHand":3}]""");
        s.MatFiles = Json("""[{"id":"BN-002","retired":true},{"id":"BR-001","art":"https://files.example/new.jpg"},{"id":"BN-001","art":"/_blob/x"}]""");
        s.NewCodes = Json("""[{"id":"PO-031","name":"New poster","language":"Danish"},{"id":"TK-050","name":"Test kit sheet"},{"id":"QX-001","name":"Lanyards"},{"id":"BN-001","name":"Duplicate"}]""");
        s.MatCats = Json("""[{"id":"QX","name":"Lanyards & badges"}]""");
        var items = HubCatalogueMerge.Build(s, Hub).ToDictionary(i => i.Sku);

        Assert.Equal(5, items["BN-001"].Stock);
        Assert.Equal("Denmark", items["BN-001"].StoredAt);
        Assert.Equal("https://hub.example/cat/images/banners/BN-001.jpg", items["BN-001"].ImageUrl); // a hub-only file link isn't a picture
        Assert.Equal("dnalife roll-up", items["BN-001"].Name); // a new code never overwrites an existing item
        Assert.False(items["BN-002"].Active);
        Assert.Equal("Retired", items["BN-002"].Status);
        Assert.Equal(0, items["BR-001"].Stock); // not counted yet
        Assert.Equal("https://files.example/new.jpg", items["BR-001"].ImageUrl);
        Assert.Equal(CatalogueCategory.Poster, items["PO-031"].Category);
        Assert.Equal("Danish", items["PO-031"].Language);
        Assert.Equal("New", items["PO-031"].Status);
        Assert.Equal("Lanyards & badges", items["QX-001"].Section);
        Assert.False(items.ContainsKey("TK-050")); // test kit instructions aren't event materials
        Assert.False(items.ContainsKey("ZZ-9")); // stock with no catalogue item
    }

    [Fact] public void PicturesComeFromTheHubTheOldSiteOrMemory()
    {
        var s = Snap();
        s.MissingFiles.Add("images/brochures/BR 001.jpg");
        var pics = new HubPictures();
        var batch = pics.Next();
        var items = HubCatalogueMerge.Build(s, Hub, batch).ToDictionary(i => i.Sku);
        pics.Swap(batch);
        Assert.Equal("https://hub.example/cat/images/banners/BN-001.jpg", items["BN-001"].ImageUrl);
        Assert.Equal(HubCatalogueMerge.OldSite + "/images/brochures/BR%20001.jpg", items["BR-001"].ImageUrl); // not on the hub
        Assert.StartsWith("/catalogue/hub-picture/BN-002/1?v=", items["BN-002"].ImageUrl); // kept inside the hub's file
        Assert.Equal("image/jpeg", pics.Get("BN-002", 1)?.ContentType);
        Assert.Equal(items["BN-002"].ImageUrl, HubPictures.Src(items["BN-002"].ImageUrl));
        Assert.Null(HubPictures.Src("/somewhere/else.jpg"));
    }

    [Fact] public void SettingsNeedAWebAddress()
    {
        Environment.SetEnvironmentVariable("DESIGN_HUB_URL", "not a url");
        try { Assert.False(HubSettings.FromEnvironment().On); }
        finally { Environment.SetEnvironmentVariable("DESIGN_HUB_URL", null); }
    }
}
