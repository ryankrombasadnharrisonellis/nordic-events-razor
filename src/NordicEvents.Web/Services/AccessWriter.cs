using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

// Who else works on an event and what they may see or change there (the Node app's /events/:id/access routes).
// Writes are conditional: sending the same form twice changes nothing the second time and logs nothing.
public class AccessWriter(AppDb db)
{
    public sealed record Grant(IReadOnlyDictionary<string, Level> Areas, bool CanEditEvent, bool CanChangeStatus, bool CanManageAccess)
    {
        public static Grant From(AccessPreset p) => new(p.Areas, p.CanEditEvent, p.CanChangeStatus, p.CanManageAccess);

        public static Grant? Combine(IEnumerable<string> keys)
        {
            var selected = keys.Distinct().Select(AccessPresets.Find).OfType<AccessPreset>().ToList();
            if (selected.Count == 0) return null;
            return new(Access.Areas.ToDictionary(a => a.Key, a => selected.Max(p => p.Areas[a.Key])),
                selected.Any(p => p.CanEditEvent), selected.Any(p => p.CanChangeStatus), selected.Any(p => p.CanManageAccess));
        }
    }

    // Who can be given access on this event: staff, finance and viewer logins other than the event's owner
    public async Task<string?> CheckPersonAsync(string eventId, string? ownerId, string userId)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null || !user.Active) return "That person is no longer active";
        if (Access.FullRoles.Contains(user.Role))
            return $"{user.Name} is an {(user.Role == Role.Admin ? "admin" : "event manager")} and can already see and change everything";
        if (user.Id == ownerId) return $"{user.Name} owns this event and already has full access";
        return null;
    }

    // Add or change one person's access. Returns the problem, or null when saved (or nothing needed saving).
    public async Task<(string? Problem, bool Changed)> SetAsync(string eventId, string userId, Grant g, CurrentUser me, bool inOwnTransaction = true)
    {
        var ownerId = await db.Events.Where(e => e.Id == eventId).Select(e => e.OwnerId).FirstOrDefaultAsync();
        var problem = await CheckPersonAsync(eventId, ownerId, userId);
        if (problem is not null) return (problem, false);
        var name = await db.Users.Where(u => u.Id == userId).Select(u => u.Name).FirstAsync();
        var json = AccessPresets.ToJson(g.Areas);

        await using var tx = inOwnTransaction ? await db.Database.BeginTransactionAsync() : null;
        var id = Ids.New();
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "EventAccess" ("id", "eventId", "userId", "areas", "canEditEvent", "canChangeStatus", "canManageAccess", "createdAt", "updatedAt")
            VALUES ({id}, {eventId}, {userId}, {json}::jsonb, {g.CanEditEvent}, {g.CanChangeStatus}, {g.CanManageAccess}, now() AT TIME ZONE 'UTC', now() AT TIME ZONE 'UTC')
            ON CONFLICT ("eventId", "userId") DO NOTHING
            """);
        var changed = added > 0 || await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "EventAccess" SET "areas" = {json}::jsonb, "canEditEvent" = {g.CanEditEvent}, "canChangeStatus" = {g.CanChangeStatus},
                "canManageAccess" = {g.CanManageAccess}, "updatedAt" = now() AT TIME ZONE 'UTC'
            WHERE "eventId" = {eventId} AND "userId" = {userId}
              AND ("areas" IS DISTINCT FROM {json}::jsonb OR "canEditEvent" <> {g.CanEditEvent}
                   OR "canChangeStatus" <> {g.CanChangeStatus} OR "canManageAccess" <> {g.CanManageAccess})
            """) > 0;
        if (changed)
        {
            var rowId = await db.EventAccess.Where(a => a.EventId == eventId && a.UserId == userId).Select(a => a.Id).FirstAsync();
            db.Activities.Add(new Activity
            {
                EventId = eventId, UserId = me.Id, Action = added > 0 ? "created" : "updated", Entity = "EventAccess", EntityId = rowId,
                Summary = added > 0 ? $"Gave access to {name}" : $"Changed access for {name}",
            });
            await db.SaveChangesAsync();
        }
        if (tx is not null) await tx.CommitAsync();
        return (null, changed);
    }

    public async Task<bool> RemoveAsync(string eventId, string userId, CurrentUser me)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var row = await db.EventAccess.Include(a => a.User).AsNoTracking().FirstOrDefaultAsync(a => a.EventId == eventId && a.UserId == userId);
        if (row is null) return false;
        var n = await db.EventAccess.Where(a => a.Id == row.Id).ExecuteDeleteAsync();
        if (n > 0)
        {
            db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = "deleted", Entity = "EventAccess", EntityId = row.Id, Summary = $"Removed {row.User?.Name}'s access" });
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return n > 0;
    }

    // The detail form: one level per area ("hidden" / "view" / "edit"), missing ones view-only
    public static Dictionary<string, Level> AreasFromForm(Func<string, string?> value) =>
        Access.Areas.ToDictionary(a => a.Key, a => Enum.TryParse<Level>(value(a.Key), ignoreCase: true, out var l) ? l : Level.View);
}
