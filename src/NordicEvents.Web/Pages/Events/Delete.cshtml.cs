using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Events;

// Delete an event: says what goes with it, then asks for the event's name. Admins and event managers only.
// An event that boxes or materials have been sent to can't be deleted; the page offers Cancel event instead.
public class DeleteModel(AppDb db, EventWriter writer) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty] public string? ConfirmName { get; set; }
    public Event Event { get; private set; } = null!;
    public EventWriter.DeleteCheck Check { get; private set; } = null!;
    public string? Problem { get; private set; }

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        if (!Access.CanManageEvents(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        Event = e;
        Id = e.Id;
        Check = await writer.CheckDeleteAsync(e.Id);
        return null;
    }

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ?? Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        var refused = await writer.DeleteAsync(Event.Id, ConfirmName, Me);
        if (refused is not null)
        {
            Problem = refused;
            Check = await writer.CheckDeleteAsync(Event.Id);
            return Page();
        }
        Flash($"{Event.Name} was deleted.");
        return Redirect("/events");
    }
}
