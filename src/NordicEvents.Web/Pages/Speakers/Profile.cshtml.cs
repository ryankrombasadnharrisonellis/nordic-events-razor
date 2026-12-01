using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Speakers;

public class ProfileModel(AppDb db) : AppPage(db)
{
    public Speaker Person { get; private set; } = null!;
    public bool CanEdit => Access.CanEdit(Me.Role);
    public bool ShowsFees => Access.CanManageSpeakerFees(Me.Role);
    public IReadOnlyList<(Event Event, AttendanceStatus Status)> Events { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string id)
    {
        if (await Db.Speakers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id) is not { } speaker) return NotFound();
        Person = speaker;
        var rows = await (from p in Db.EventStaff.AsNoTracking() join e in Db.Events.AsNoTracking() on p.EventId equals e.Id
                          where p.SpeakerId == id orderby e.StartDate descending select new { Event = e, p.Status }).ToListAsync();
        var eventIds = rows.Select(r => r.Event.Id).ToArray();
        var grants = await Db.EventAccess.AsNoTracking().Where(a => a.UserId == Me.Id && eventIds.Contains(a.EventId)).ToDictionaryAsync(a => a.EventId);
        Events = rows.Where(r => Access.From(Me.Role, grants.GetValueOrDefault(r.Event.Id), r.Event.OwnerId == Me.Id).Sees("agenda"))
            .Select(r => (r.Event, r.Status)).ToList();
        return Page();
    }
}
