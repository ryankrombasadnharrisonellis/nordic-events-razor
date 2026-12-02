using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;

namespace NordicEvents.Web.Pages.Catalogue;

// One printable list (Node: CatalogueListPage + the /catalogue-list-items routes): grouped by where items are stored so
// whoever packs walks each store once; tick off on screen (saved straight away) or print with tick boxes.
public class ListModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public CatalogueList L { get; private set; } = null!;
    public bool CanEdit => CatalogueShared.MayEdit(Me);
    public int Ticked => L.Items.Count(x => x.Checked);
    public int Pieces => L.Items.Sum(x => x.Quantity);
    public IEnumerable<(string Place, List<CatalogueListItem> Lines)> ByPlace =>
        L.Items.GroupBy(x => x.CatalogueItem!.StoredAt ?? "Storage not recorded").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.ToList()));

    private bool Quiet => Request.Headers["X-Quiet"] == "1";

    public async Task<IActionResult> OnGetAsync()
    {
        var l = await Db.CatalogueLists.AsNoTracking().Include(x => x.Event).Include(x => x.Items).ThenInclude(i => i.CatalogueItem).FirstOrDefaultAsync(x => x.Id == Id);
        if (l is null) return NotFound();
        l.Items = l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
        L = l;
        return Page();
    }

    // Change one line: tick, quantity or note
    public async Task<IActionResult> OnPostLineAsync(string lineId, bool? isChecked, string? quantity, string? note, bool hasNote)
    {
        if (!CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var line = await Db.CatalogueListItems.Include(x => x.CatalogueItem).FirstOrDefaultAsync(x => x.Id == lineId && x.ListId == Id) ?? throw new UserError("That line is no longer on the list");
            if (isChecked is { } c) line.Checked = c;
            if (quantity is not null)
            {
                if (!int.TryParse(quantity, out var n) || n is < 1 or > 100000) throw new UserError("Quantity must be a whole number of 1 or more");
                line.Quantity = n;
            }
            if (hasNote) line.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 500)];
            Db.ChangeTracker.DetectChanges();
            var changed = Db.Entry(line).Properties.Where(p => p.IsModified).Select(p => ActivityNames.Label(p.Metadata.Name)).ToList();
            if (changed.Count > 0) await WriteActivityAsync("updated", $"Updated {line.CatalogueItem?.Name ?? "item"} · {string.Join(", ", changed)}");
            await Db.SaveChangesAsync();
        }
        catch (UserError ex) { return Problem(ex.Message); }
        return Quiet ? new NoContentResult() : Redirect($"/catalogue/lists/{Id}#line-{lineId}");
    }

    public async Task<IActionResult> OnPostRemoveAsync(string lineId)
    {
        if (!CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
        await using var tx = await Db.Database.BeginTransactionAsync();
        var line = await Db.CatalogueListItems.AsNoTracking().Include(x => x.CatalogueItem).FirstOrDefaultAsync(x => x.Id == lineId && x.ListId == Id);
        if (line is null || await Db.CatalogueListItems.Where(x => x.Id == lineId && x.ListId == Id).ExecuteDeleteAsync() == 0) return Problem("That line is no longer on the list");
        await WriteActivityAsync("deleted", $"Removed {line.CatalogueItem?.Name ?? "item"}");
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return Redirect($"/catalogue/lists/{Id}");
    }

    // Untick everything, to use the list again
    public async Task<IActionResult> OnPostUntickAsync()
    {
        if (!CanEdit) return StatusCode(StatusCodes.Status403Forbidden);
        await using var tx = await Db.Database.BeginTransactionAsync();
        var n = await Db.CatalogueListItems.Where(x => x.ListId == Id && x.Checked).ExecuteUpdateAsync(u => u.SetProperty(x => x.Checked, false));
        if (n > 0) { await WriteActivityAsync("updated", $"Unticked {n} checklist items"); await Db.SaveChangesAsync(); }
        await tx.CommitAsync();
        Flash("Everything unticked.");
        return Redirect($"/catalogue/lists/{Id}");
    }

    private async Task WriteActivityAsync(string action, string message)
    {
        var list = await Db.CatalogueLists.AsNoTracking().FirstAsync(x => x.Id == Id);
        Db.Activities.Add(new() { UserId = Me.Id, EventId = list.EventId, Action = action, Entity = "CatalogueListItem",
            EntityId = Id, Summary = $"{message} · {list.Name}" });
    }

    private IActionResult Problem(string message)
    {
        if (Quiet) return BadRequest(message);
        TempData["Problem"] = message;
        return Redirect($"/catalogue/lists/{Id}");
    }
}
