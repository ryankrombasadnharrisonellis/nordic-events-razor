using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Events;

// Team access: who else works on the event and what they may see or change (the Node app's AccessEditor).
// Only people who may manage access on this event reach the page; everyone else gets 403.
public class AccessModel(AppDb db, AccessWriter writer) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Open { get; set; } // the person whose detail grid is open

    public Event Event { get; private set; } = null!;
    public List<EventAccess> Rows { get; private set; } = [];
    public List<User> Choices { get; private set; } = [];
    public List<User> AlwaysFull { get; private set; } = [];
    public List<User> UsualRights { get; private set; } = [];
    // Tabs each person may edit because they own an open task there: user id → (tab label, task titles)
    public Dictionary<string, List<(string Tab, List<string> Tasks)>> FromTasks { get; private set; } = [];

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).Include(x => x.Owner)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!rights.CanManageAccess || !Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        Rows = await Db.EventAccess.AsNoTracking().Include(a => a.User).Where(a => a.EventId == e.Id && a.User!.Active && a.UserId != e.OwnerId && AccessPresets.NeedsAccess.Contains(a.User.Role)).OrderBy(a => a.User!.Name).ToListAsync();
        var users = await Db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.Name).ToListAsync();
        var taken = Rows.Select(r => r.UserId).ToHashSet();
        Choices = users.Where(u => AccessPresets.NeedsAccess.Contains(u.Role) && u.Id != e.OwnerId && !taken.Contains(u.Id)).ToList();
        AlwaysFull = users.Where(u => Access.FullRoles.Contains(u.Role) || (u.Id == e.OwnerId && u.Role != Role.Viewer)).ToList();
        UsualRights = users.Where(u => !taken.Contains(u.Id) && !AlwaysFull.Any(full => full.Id == u.Id)).ToList();
        var open = await Db.Tasks.AsNoTracking().Include(t => t.Owners)
            .Where(t => t.EventId == e.Id && t.Status != NordicEvents.Web.Data.TaskStatus.Done && t.Category != null).ToListAsync();
        var rowsByUser = Rows.ToDictionary(r => r.UserId);
        foreach (var u in users.Where(u => !AlwaysFull.Any(f => f.Id == u.Id)))
        {
            var mine = open.Where(t => t.Owners.Any(o => o.UserId == u.Id)).ToList();
            var r = Access.From(u.Role, rowsByUser.GetValueOrDefault(u.Id), taskAreas: mine.Select(t => t.Category));
            if (r.FromTasks.Count == 0) continue;
            FromTasks[u.Id] = r.FromTasks.Select(a => (Access.AreaLabel(a),
                mine.Where(t => Access.TaskTab(t.Category) == a).Select(t => t.Title).ToList())).ToList();
        }
        return null;
    }

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ?? Page();

    private IActionResult Back(string? open = null) => Redirect($"/events/{Id}/access{(open is null ? "" : "?open=" + Uri.EscapeDataString(open))}#{(open is null ? "people" : "p-" + Uri.EscapeDataString(open))}");

    private IActionResult Done(string? problem, string ok, string? open = null)
    {
        if (problem is null) Flash(ok); else TempData["Problem"] = problem;
        return Back(open);
    }

    public async Task<IActionResult> OnPostAddAsync(string userId, [FromForm(Name = "preset")] string[] presets)
    {
        if (await LoadAsync() is { } stop) return stop;
        if (!Choices.Any(u => u.Id == userId)) return Done("Choose an available team member.", "");
        var grant = AccessWriter.Grant.Combine(presets);
        if (grant is null) return Done("Choose at least one access option.", "");
        var (problem, _) = await writer.SetAsync(Id, userId, grant, Me);
        return Done(problem, "Access saved. You can now fine-tune individual areas.", userId);
    }

    public async Task<IActionResult> OnPostPresetAsync(string userId, [FromForm(Name = "preset")] string[] presets)
    {
        if (await LoadAsync() is { } stop) return stop;
        if (!Rows.Any(r => r.UserId == userId)) return Done("This person has no custom access to update.", "");
        var grant = AccessWriter.Grant.Combine(presets);
        if (grant is null) return Done("Choose at least one access option.", "", userId);
        var (problem, changed) = await writer.SetAsync(Id, userId, grant, Me);
        return Done(problem, changed ? "Access options applied." : "Nothing to change.", userId);
    }

    public async Task<IActionResult> OnPostDetailAsync(string userId, bool canEditEvent, bool canChangeStatus, bool canManageAccess)
    {
        if (await LoadAsync() is { } stop) return stop;
        if (!Rows.Any(r => r.UserId == userId)) return Done("This person has no custom access to update.", "");
        var areas = AccessWriter.AreasFromForm(k => Request.Form[$"area_{k}"].FirstOrDefault());
        var (problem, changed) = await writer.SetAsync(Id, userId, new AccessWriter.Grant(areas, canEditEvent, canChangeStatus, canManageAccess), Me);
        return Done(problem, changed ? "Access saved." : "Nothing to change.", userId);
    }

    public async Task<IActionResult> OnPostRemoveAsync(string userId)
    {
        if (await LoadAsync() is { } stop) return stop;
        var name = Rows.FirstOrDefault(r => r.UserId == userId)?.User?.Name;
        var removed = await writer.RemoveAsync(Id, userId, Me);
        return Done(null, removed ? $"{name} removed. They keep their usual rights." : "That person had no access set on this event.");
    }
}
