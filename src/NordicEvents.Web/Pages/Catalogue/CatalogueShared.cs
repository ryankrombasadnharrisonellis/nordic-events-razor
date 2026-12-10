using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Catalogue;

// What the catalogue pages share: who may book materials, and planning an event from the catalogue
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
}
