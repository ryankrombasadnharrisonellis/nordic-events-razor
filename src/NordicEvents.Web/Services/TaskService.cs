using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using TaskStatus = NordicEvents.Web.Data.TaskStatus;

namespace NordicEvents.Web.Services;

// Tasks across events (the Node app's server/routes/tasks.js): who may tick or delegate a task, ticking,
// delegating several tasks at once and adding a checklist to an event that already exists.
// Single tasks are added / edited / removed through the record forms (Records/Kinds.cs).
public class TaskService(AppDb db)
{
    // canAssign = pick the owners and change anything; canTick = mark it done
    public static (bool CanAssign, bool CanTick) Rights(CurrentUser me, EventRights r, EventTask t)
    {
        var canAssign = r.Full || (r.Custom && r.Edits("tasks"));
        var mine = t.Owners.Any(o => o.UserId == me.Id);
        var canTick = canAssign || (mine && (r.Custom ? r.Sees("tasks") : me.Role is Role.Staff or Role.Finance));
        return (canAssign, canTick);
    }

    // Tick done / open again. Conditional: a second click or a second person changes nothing and logs nothing.
    public async Task<bool> TickAsync(EventTask task, bool done, CurrentUser me)
    {
        var to = done ? TaskStatus.Done : TaskStatus.Todo;
        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = await db.Tasks.Where(t => t.Id == task.Id && t.Status != to)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, to).SetProperty(t => t.CompletedAt, done ? DateTime.UtcNow : null));
        if (changed > 0)
        {
            db.Activities.Add(new Activity
            {
                EventId = task.EventId, UserId = me.Id, Action = "updated", Entity = "Task", EntityId = task.Id,
                Summary = done ? $"Completed \"{task.Title}\"" : $"Task \"{task.Title}\" moved to to do",
            });
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return changed > 0;
    }

    public static readonly string[] Modes = ["add", "replace", "remove", "clear"];

    // Delegate several tasks (any events) at once:
    //   add - add these people as owners (others stay) · replace - they become the only owners
    //   remove - take these people off · clear - no owners
    public async Task<int> AssignAsync(IEnumerable<string> taskIds, string mode, IEnumerable<string> userIds, CurrentUser me)
    {
        var ids = taskIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (ids.Count == 0) throw new UserError("Pick at least one task");
        if (!Modes.Contains(mode)) mode = "replace";
        var people = mode == "clear" ? [] : await TaskOwners.CheckAsync(db, userIds);
        if (mode != "clear" && people.Count == 0) throw new UserError("Pick who to give the tasks to");
        var tasks = await db.Tasks.Include(t => t.Owners).Where(t => ids.Contains(t.Id)).ToListAsync();
        if (tasks.Count != ids.Count) throw new UserError("Some of those tasks no longer exist - refresh and try again");
        var rights = await Access.MapAsync(db, me);
        if (tasks.Any(t => !Rights(me, rights(t.EventId), t).CanAssign)) throw new NotAllowed("You can only delegate tasks on events where you can edit tasks");
        var names = string.Join(", ", await db.Users.Where(u => people.Contains(u.Id)).OrderBy(u => u.Name).Select(u => u.Name).ToListAsync());

        await using var tx = await db.Database.BeginTransactionAsync();
        var changedByEvent = new Dictionary<string, List<string>>();
        foreach (var t in tasks)
        {
            var before = t.Owners.Select(o => o.UserId).ToHashSet();
            var after = mode switch
            {
                "add" => before.Union(people).ToHashSet(),
                "remove" => before.Except(people).ToHashSet(),
                "clear" => [],
                _ => people.ToHashSet(),
            };
            if (before.SetEquals(after)) continue; // nothing to do: sending the same change twice logs nothing
            await db.TaskOwners.Where(o => o.TaskId == t.Id && !after.Contains(o.UserId)).ExecuteDeleteAsync();
            foreach (var id in after.Except(before)) db.TaskOwners.Add(new TaskOwner { TaskId = t.Id, UserId = id });
            (changedByEvent.TryGetValue(t.EventId, out var list) ? list : changedByEvent[t.EventId] = []).Add(t.Id);
        }
        foreach (var (eventId, list) in changedByEvent)
        {
            var n = $"{list.Count} task{(list.Count > 1 ? "s" : "")}";
            var text = mode switch { "add" => $"Added {names} as owner of {n}", "replace" => $"Gave {n} to {names}", "remove" => $"Took {names} off {n}", _ => $"Took the owners off {n}" };
            db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = "updated", Entity = "Task", EntityId = list.Count == 1 ? list[0] : null, Summary = text });
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return changedByEvent.Values.Sum(l => l.Count);
    }

    public sealed record ChecklistResult(int Added, int Skipped, int Late);

    // Add a checklist's steps to an event that already exists (steps already on the event are skipped,
    // so adding the same checklist twice adds nothing the second time)
    public async Task<ChecklistResult> ApplyChecklistAsync(string eventId, string templateId, IEnumerable<string>? ownerIds, CurrentUser me, EventRights rights)
    {
        if (!(rights.Full || (rights.Custom && rights.Edits("tasks")))) throw new NotAllowed("Only people who can edit tasks on this event can add a checklist");
        var e = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId) ?? throw new UserError("Event not found");
        var template = await db.ChecklistTemplates.AsNoTracking().Include(t => t.Items).FirstOrDefaultAsync(t => t.Id == templateId) ?? throw new UserError("Pick a checklist");
        // Owners of the new tasks: as picked (several allowed), else the event's owner
        var picked = ownerIds?.Where(x => !string.IsNullOrWhiteSpace(x)).ToList() ?? [];
        var owners = picked.Count > 0 ? await TaskOwners.CheckAsync(db, picked) : e.OwnerId is null ? [] : [e.OwnerId];

        await using var tx = await db.Database.BeginTransactionAsync();
        // Under a lock on the event, so two people adding the same checklist at once add it once
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Event\" WHERE \"id\" = {eventId} FOR UPDATE");
        var have = (await db.Tasks.Where(t => t.EventId == eventId).Select(t => t.Title).ToListAsync()).Select(t => t.Trim().ToLowerInvariant()).ToHashSet();
        var items = template.Items.Where(i => !have.Contains(i.Title.Trim().ToLowerInvariant())).ToList();
        var (tasks, late) = EventWriter.TasksFromTemplate(items, e.StartDate, e.EndDate, DateTime.UtcNow);
        foreach (var t in tasks)
        {
            var task = new EventTask { EventId = eventId, Title = t.Title, Phase = t.Phase, Category = t.Category, Priority = t.Priority, SortOrder = t.SortOrder, DueDate = t.DueDate, Description = t.Description };
            foreach (var o in owners) task.Owners.Add(new TaskOwner { TaskId = task.Id, UserId = o });
            db.Tasks.Add(task);
        }
        if (tasks.Count > 0)
            db.Activities.Add(new Activity
            {
                EventId = eventId, UserId = me.Id, Action = "created", Entity = "Task",
                Summary = $"Added {tasks.Count} tasks from \"{template.Name}\"{(late > 0 ? $" ({late} already late, due today)" : "")}",
            });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(tasks.Count, template.Items.Count - items.Count, late);
    }
}
