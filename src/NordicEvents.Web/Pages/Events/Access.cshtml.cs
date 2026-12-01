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

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).Include(x => x.Owner)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!rights.CanManageAccess || !Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        Rows = await Db.EventAccess.AsNoTracking().Include(a => a.User).Where(a => a.EventId == e.Id).OrderBy(a => a.CreatedAt).ToListAsync();
        var users = await Db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.Name).ToListAsync();
        var taken = Rows.Select(r => r.UserId).ToHashSet();
        Choices = users.Where(u => AccessPresets.NeedsAccess.Contains(u.Role) && u.Id != e.OwnerId && !taken.Contains(u.Id)).ToList();
        AlwaysFull = users.Where(u => !AccessPresets.NeedsAccess.Contains(u.Role) || u.Id == e.OwnerId).ToList();
        return null;
    }

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ?? Page();

    private IActionResult Back(string? open = null) => Redirect($"/events/{Id}/access{(open is null ? "" : "?open=" + Uri.EscapeDataString(open))}#people");

    private IActionResult Done(string? problem, string ok, string? open = null)
    {
        if (problem is null) Flash(ok); else TempData["Problem"] = problem;
        return Back(open);
    }

    public async Task<IActionResult> OnPostAddAsync(string userId, string preset)
    {
        if (await LoadAsync() is { } stop) return stop;
        var p = AccessPresets.Find(preset) ?? AccessPresets.All[0];
        if (string.IsNullOrEmpty(userId)) return Done("Pick a person to add", "");
        var (problem, _) = await writer.SetAsync(Id, userId, AccessWriter.Grant.From(p), Me);
        var name = await Db.Users.Where(u => u.Id == userId).Select(u => u.Name).FirstOrDefaultAsync();
        return Done(problem, $"{name} added as {p.Name.ToLowerInvariant()}.");
    }

    public async Task<IActionResult> OnPostPresetAsync(string userId, string preset)
    {
        if (await LoadAsync() is { } stop) return stop;
        var p = AccessPresets.Find(preset);
        if (p is null) return Done("Pick what they can do", "");
        var (problem, _) = await writer.SetAsync(Id, userId, AccessWriter.Grant.From(p), Me);
        return Done(problem, $"Access changed to {p.Name.ToLowerInvariant()}.");
    }

    public async Task<IActionResult> OnPostDetailAsync(string userId, bool canEditEvent, bool canChangeStatus, bool canManageAccess)
    {
        if (await LoadAsync() is { } stop) return stop;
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
