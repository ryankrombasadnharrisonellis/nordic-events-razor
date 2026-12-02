using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Catalogue;

// What the catalogue pages share: who may change things, planning an event from the catalogue, adding to a list
public static class CatalogueShared
{
    public static bool MayEdit(CurrentUser me) => Access.CanEdit(me.Role);

    // Planning mode: the person must be able to change this event's materials (same check as the event's own catalogue page)
    public static async Task<Event?> PlanEventAsync(AppDb db, CurrentUser me, string? id)
    {
        if (string.IsNullOrEmpty(id) || !MayEdit(me)) return null;
        var e = await db.Events.AsNoTracking().Include(x => x.Kit).FirstOrDefaultAsync(x => x.Id == id);
        if (e is null) return null;
        var rights = await Access.ForEventAsync(db, me, e.Id);
        return rights.Sees("kit") && MaterialsService.MayChange(me, rights) && RecordService.CanOpen(Kinds.Kit, me, rights, null) ? e : null;
    }

    // Events that can still be planned: not over, not cancelled or closed
    public static Task<List<Event>> UpcomingAsync(AppDb db)
    {
        var now = DateTime.UtcNow; // a parameter, not the database's now() (a different timestamp type)
        return db.Events.AsNoTracking().Where(e => e.EndDate >= now && e.Status != EventStatus.Cancelled && e.Status != EventStatus.Closed)
            .OrderBy(e => e.StartDate).ToListAsync();
    }

    // Add to a printable list: adding one that's already there adds to its quantity. A list books no stock.
    public static async Task<string> AddToListAsync(AppDb db, CurrentUser user, string listId, string itemId, int quantity)
    {
        if (quantity is < 1 or > 100000) throw new UserError("Quantity must be a whole number of 1 or more");
        await using var tx = await db.Database.BeginTransactionAsync();
        var list = await db.CatalogueLists.FirstOrDefaultAsync(l => l.Id == listId) ?? throw new UserError("That list no longer exists");
        var item = await db.CatalogueItems.AsNoTracking().FirstOrDefaultAsync(c => c.Id == itemId && c.Active) ?? throw new UserError("That item is no longer in the catalogue");
        var sort = await db.CatalogueListItems.CountAsync(x => x.ListId == list.Id);
        // One statement, so two quick clicks can't make two lines for the same item
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "CatalogueListItem" (id, "listId", "catalogueItemId", quantity, checked, "sortOrder")
            VALUES ({Ids.New()}, {list.Id}, {item.Id}, {quantity}, false, {sort})
            ON CONFLICT ("listId", "catalogueItemId") DO UPDATE SET quantity = "CatalogueListItem".quantity + EXCLUDED.quantity
            """);
        list.UpdatedAt = DateTime.UtcNow;
        var summary = $"Added {quantity}× {item.Name} to \"{list.Name}\"";
        db.Activities.Add(new() { UserId = user.Id, EventId = list.EventId, Action = "added", Entity = "CatalogueListItem", EntityId = list.Id, Summary = summary });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return summary;
    }
}
