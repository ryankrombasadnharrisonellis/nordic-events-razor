using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Speakers;

// Speaker directory across all events (the Node app's Speakers page). Adding a speaker to an event happens on the
// event's Agenda & speakers tab (or Staff & travel).
public class IndexModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public sealed record Row(Speaker Speaker, List<(Event Event, AttendanceStatus Status)> Events);
    public List<Row> All { get; private set; } = [];
    public List<Row> Shown { get; private set; } = [];
    public bool CanEdit => Access.CanEdit(Me.Role);

    // A photo link from the database is used only when it's a web address
    public static string? Photo(Speaker s) => s.PhotoUrl is { } u && (u.StartsWith("https://") || u.StartsWith("http://")) ? u : null;

    public async Task OnGetAsync()
    {
        var speakers = await Db.Speakers.AsNoTracking().OrderBy(s => s.Name).ToListAsync();
        var slots = await (from p in Db.EventStaff join e in Db.Events on p.EventId equals e.Id where p.SpeakerId != null select new { p.SpeakerId, p.Status, Event = e }).AsNoTracking().ToListAsync();
        All = speakers.Select(s => new Row(s, slots.Where(x => x.SpeakerId == s.Id).OrderBy(x => x.Event.StartDate).Select(x => (x.Event, x.Status)).ToList())).ToList();
        var words = (Q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Shown = All.Where(r => words.All(w => $"{r.Speaker.Name} {r.Speaker.Title} {r.Speaker.Organisation} {r.Speaker.Topics} {string.Join(' ', r.Events.Select(x => x.Event.Name))}"
            .Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}
