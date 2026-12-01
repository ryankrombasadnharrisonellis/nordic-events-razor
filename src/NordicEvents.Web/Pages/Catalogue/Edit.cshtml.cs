using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Catalogue;

// Add to the catalogue (/catalogue/new) or change an item's details (/catalogue/{id}/edit); "Take out of the catalogue"
// hides it (events that have it keep it on their list). Node: POST / PATCH / DELETE /catalogue in materials.js.
public class EditModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Id { get; set; }
    public CatalogueItem? Item { get; private set; }
    public string FormId { get; private set; } = Ids.New();
    public Dictionary<string, string[]> Values { get; private set; } = [];
    public Dictionary<string, string> Errors { get; private set; } = [];
    public List<CatalogueItem> All { get; private set; } = [];

    public Field[] Fields
    {
        get
        {
            string[] Seen(Func<CatalogueItem, string?> pick) => All.Select(pick).OfType<string>().Where(s => s.Length > 0).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var fields = new List<Field>();
            if (Item is null) fields.Add(new() { Name = "type", Label = "What is it?", Required = true, Wide = true, Local = true, Placeholder = "Choose…", Options = CatalogueRules.NewTypes.Select(t => new Opt(t.Key, t.Label)).ToArray() });
            fields.AddRange(
            [
                new() { Name = "name", Label = "Name", Required = true, Wide = true, Placeholder = "e.g. DNA Hormones roll-up, Extension lead 5 m" },
                new() { Name = "kind", Label = "How it is used", Type = FieldType.Enum, EnumType = typeof(MaterialKind), Options = CatalogueRules.KindChoices, NoEmpty = true, Hint = "Decides whether stock is counted and booked for events" },
                new() { Name = "section", Label = "Section", Suggestions = Seen(i => i.Section), Placeholder = "e.g. Genetic tests, Registration desk" },
                new() { Name = "format", Label = "Format", Suggestions = Seen(i => i.Format), Placeholder = "e.g. Roll-up, A4 brochure" },
                new() { Name = "brandLabel", Label = "Brand", Suggestions = Seen(i => i.BrandLabel) },
                new() { Name = "language", Label = "Language", Suggestions = Seen(i => i.Language) },
                new() { Name = "region", Label = "Market", Placeholder = "e.g. UK, Euro countries" },
                new() { Name = "storedAt", Label = "Stored at", Suggestions = CatalogueRules.Places },
            ]);
            if (Item is null) fields.Add(new() { Name = "stockOnHand", Label = "How many we have", Type = FieldType.Int, Local = true, Show = new ShowIf("kind", ["STOCK", "CONSUMABLE", "PRINT"]), Hint = "Leave empty if not counted yet" });
            fields.AddRange(
            [
                new() { Name = "usualQty", Label = "Usual quantity for an event", Type = FieldType.Int },
                new() { Name = "dimensions", Label = "Size", Placeholder = "e.g. 85 × 200 cm" },
                new() { Name = "weightKg", Label = "Weight (kg)", Type = FieldType.Float, Step = "0.1" },
                new() { Name = "imageUrl", Label = "Picture link", Wide = true, Placeholder = "https://…" },
                new() { Name = "notes", Label = "Notes", Type = FieldType.Textarea, Wide = true },
            ]);
            return [.. fields];
        }
    }

    private async Task<IActionResult?> LoadAsync()
    {
        if (!CatalogueShared.MayEdit(Me)) return StatusCode(StatusCodes.Status403Forbidden);
        All = await Db.CatalogueItems.AsNoTracking().Where(c => c.Active).ToListAsync();
        if (string.IsNullOrEmpty(Id)) return null;
        Item = await Db.CatalogueItems.FirstOrDefaultAsync(c => c.Id == Id);
        return Item is null ? NotFound() : null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        Values = SimpleForm.Values(Fields, Item);
        if (Item is null) Values["kind"] = ["STOCK"];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? formId)
    {
        if (await LoadAsync() is { } stop) return stop;
        var fields = Fields;
        var (data, errors) = SimpleForm.Parse(fields, Request.Form);
        foreach (var k in data.Keys.ToList()) if (data[k] is string s) data[k] = s[..Math.Min(s.Length, k == "notes" ? 2000 : 300)];
        if (errors.ContainsKey("name")) errors["name"] = "Give the item a name";
        if (data.GetValueOrDefault("imageUrl") is string url && !Regex.IsMatch(url, "^https?://", RegexOptions.IgnoreCase)) errors["imageUrl"] = "Picture links must start with https://";
        if (data.GetValueOrDefault("weightKg") is decimal w && w > 2000) errors["weightKg"] = "Weight must be between 0 and 2000 kg";
        CatalogueRules.NewType? type = null;
        int stock = 0;
        if (Item is null)
        {
            type = CatalogueRules.NewTypes.FirstOrDefault(t => t.Key == Request.Form["type"].ToString());
            if (type is null) errors["type"] = "Pick what kind of item it is";
            var raw = Request.Form["stockOnHand"].ToString().Trim();
            var counts = data.GetValueOrDefault("kind") is MaterialKind k && k is MaterialKind.Stock or MaterialKind.Consumable or MaterialKind.Print;
            if (counts && raw.Length > 0 && (!int.TryParse(raw, out stock) || stock < 0)) errors["stockOnHand"] = "Stock must be a whole number of 0 or more";
            if (!counts) stock = 0;
        }
        if (errors.Count > 0)
        {
            Errors = errors;
            Values = SimpleForm.Posted(fields, Request.Form);
            if (formId is not null) FormId = formId;
            return Page();
        }

        if (Item is null)
        {
            // The form's id becomes the item's id: sending the form twice adds it once
            var id = formId is not null && Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Ids.New();
            if (await Db.CatalogueItems.AnyAsync(c => c.Id == id)) return Redirect($"/catalogue/{id}");
            await using var tx = await Db.Database.BeginTransactionAsync();
            // Next free code for this prefix, e.g. MI-043 (one at a time)
            await Db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(148415, 900)");
            var codes = await Db.CatalogueItems.Where(c => c.Sku.StartsWith(type!.Prefix + "-")).Select(c => c.Sku).ToListAsync();
            var next = codes.Select(c => int.TryParse(c.Split('-').ElementAtOrDefault(1), out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
            var item = new CatalogueItem { Id = id, Kind = type!.Kind, Category = type.Category, Sku = $"{type.Prefix}-{next:000}", StockOnHand = stock };
            RecordService.Apply(item, data);
            item.CatalogueStatus ??= "In use";
            item.IsReusable = item.Kind == MaterialKind.Stock;
            Db.CatalogueItems.Add(item);
            if (stock > 0) Db.StockMovements.Add(new StockMovement { CatalogueItemId = id, Type = StockMovementType.Adjust, Quantity = stock, Note = $"First count: {stock}", UserId = Me.Id });
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "created", Entity = "CatalogueItem", EntityId = id, Summary = $"Added {item.Name} ({item.Sku}) to the catalogue" });
            await Db.SaveChangesAsync();
            await tx.CommitAsync();
            Flash($"{item.Name} added to the catalogue as {item.Sku}.");
            return Redirect($"/catalogue/{id}");
        }

        // Details; a new storage place is logged as a stock movement (like a move)
        var newPlace = data.GetValueOrDefault("storedAt") as string;
        data.Remove("storedAt");
        var before = RecordService.Snapshot(Item);
        RecordService.Apply(Item, data);
        var changed = SimpleForm.Changed(Item, before);
        if (changed) await Db.SaveChangesAsync();
        var moved = newPlace != Item.StoredAt ? await CatalogueService.ChangeStockAsync(Db, Me, Item.Id, null, newPlace ?? "", null) : null;
        Flash(changed || moved is not null ? "Changes saved." : "Nothing to change.");
        return Redirect($"/catalogue/{Item.Id}");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        if (Item is null) return NotFound();
        if (await Db.CatalogueItems.Where(c => c.Id == Item.Id && c.Active).ExecuteUpdateAsync(u => u.SetProperty(c => c.Active, false)) > 0)
        {
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "deleted", Entity = "CatalogueItem", EntityId = Item.Id, Summary = $"Took {Item.Name} ({Item.Sku}) out of the catalogue" });
            Db.Entry(Item).State = EntityState.Detached;
            await Db.SaveChangesAsync();
        }
        Flash("Taken out of the catalogue.");
        return Redirect("/catalogue");
    }
}
