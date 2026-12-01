using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Events;

// New event (/events/new) and Edit event (/events/{id}/edit): the Node wizard's four sections on one form.
// Creating: admins and event managers. Editing: full access on the event, or "can change details" (EventAccess).
public class EditModel(AppDb db, EventWriter writer, IWebHostEnvironment env) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Id { get; set; }
    [BindProperty] public EventInput Input { get; set; } = new();

    public bool Creating => string.IsNullOrEmpty(Id);
    public Event? Existing { get; private set; }
    public Dictionary<string, string> Errors { get; private set; } = [];
    public List<Brand> Brands { get; private set; } = [];
    public List<Venue> Venues { get; private set; } = [];
    public List<User> People { get; private set; } = [];
    public List<User> NeedsAccess { get; private set; } = [];
    public List<(string Id, string Name, EventType? Type, int Steps)> Checklists { get; private set; } = [];
    public List<(string Token, string Name, string Hex)> Accents => EventOptions.Accents(env.WebRootPath);
    public string? Error(string field) => Errors.GetValueOrDefault(field);

    private async Task<IActionResult?> GuardAsync()
    {
        if (!Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        if (Creating) return Access.CanManageEvents(Me.Role) ? null : StatusCode(StatusCodes.Status403Forbidden);
        Existing = await Db.Events.Include(e => e.Brands).AsNoTracking().FirstOrDefaultAsync(e => e.Id == Id || e.Slug == Id);
        if (Existing is null) return NotFound();
        Id = Existing.Id;
        var rights = await Access.ForEventAsync(Db, Me, Existing.Id);
        return rights.Full || rights.CanEditEvent ? null : StatusCode(StatusCodes.Status403Forbidden);
    }

    private async Task LoadListsAsync()
    {
        Brands = await Db.Brands.OrderBy(b => b.Name).AsNoTracking().ToListAsync();
        Venues = await Db.Venues.OrderBy(v => v.Name).AsNoTracking().ToListAsync();
        People = await Db.Users.Where(u => u.Active && u.Role != Role.Viewer).OrderBy(u => u.Name).AsNoTracking().ToListAsync();
        NeedsAccess = await Db.Users.Where(u => u.Active && AccessPresets.NeedsAccess.Contains(u.Role)).OrderBy(u => u.Name).AsNoTracking().ToListAsync();
        Checklists = (await Db.ChecklistTemplates.OrderBy(t => t.Name).Select(t => new { t.Id, t.Name, t.EventType, Steps = t.Items.Count }).ToListAsync())
            .Select(t => (t.Id, t.Name, t.EventType, t.Steps)).ToList();
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await GuardAsync() is { } stop) return stop;
        Input = Existing is null ? new EventInput { OwnerId = Me.Id } : EventInput.From(Existing);
        await LoadListsAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await GuardAsync() is { } stop) return stop;
        var result = Creating ? await writer.CreateAsync(Input, Me, DateTime.UtcNow) : await writer.UpdateAsync(Id!, Input, Me);
        if (!result.Ok)
        {
            Errors = result.Errors;
            await LoadListsAsync();
            return Page();
        }
        Flash(Creating
            ? $"Event created{(result.TaskCount > 0 ? $" with {result.TaskCount} starting tasks{(result.LateCount > 0 ? $" ({result.LateCount} already late, due today)" : "")}" : "")}."
            : "Changes saved.");
        return Redirect($"/events/{result.Event!.Id}");
    }
}
