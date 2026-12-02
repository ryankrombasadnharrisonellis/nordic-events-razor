using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Events;

public class ProgrammeModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Day { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Room { get; set; }
    [BindProperty(SupportsGet = true)] public bool Guest { get; set; }
    public Event Event { get; private set; } = null!;
    public List<string> Days { get; private set; } = [];
    public List<string> Rooms { get; private set; } = [];
    public List<Session> Rows { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        if (!(await Access.ForEventAsync(Db, Me, e.Id)).Sees("agenda")) return StatusCode(403);
        Event = e;
        var sessions = await Db.Sessions.AsNoTracking().Where(s => s.EventId == e.Id && (!Guest || s.IsPublic))
            .Include(s => s.Speakers).ThenInclude(sp => sp.Speaker)
            .OrderBy(s => s.StartsAt).ThenBy(s => s.Title).ToListAsync();
        Days = sessions.Select(s => Tz.DayKey(s.StartsAt, e.Timezone)).Distinct().ToList();
        Rooms = sessions.Select(s => s.Room).OfType<string>().Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().Order().ToList();
        Rows = sessions.Where(s => (Day is null || Tz.DayKey(s.StartsAt, e.Timezone) == Day) && (Room is null || s.Room == Room)
            && (string.IsNullOrWhiteSpace(Q) || $"{s.Title} {s.Track} {string.Join(' ', s.Speakers.Select(x => x.Speaker?.Name))}".Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
        return Page();
    }
}
