using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;

namespace NordicEvents.Web.Pages.Suppliers;

// One venue: events held there, what people said about it, and the practical details for the day
// (Node: GET /venues/:id + VenuePage).
public class VenueModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public Venue V { get; private set; } = null!;
    public sealed record EventHere(Event Event, int Registered);
    public List<EventHere> Events { get; private set; } = [];
    public List<Review> Reviews { get; private set; } = [];
    public Dictionary<string, Event> ReviewEvents { get; private set; } = [];
    public double? ReviewAvg => Reviews.Count > 0 ? Reviews.Average(r => r.Rating) : null;

    public async Task<IActionResult> OnGetAsync()
    {
        var v = await Db.Venues.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
        if (v is null) return NotFound();
        V = v;
        Events = await Db.Events.AsNoTracking().Where(e => e.VenueId == v.Id).OrderByDescending(e => e.StartDate)
            .Select(e => new EventHere(e, e.Attendees.Count)).ToListAsync();
        Reviews = await Db.Reviews.AsNoTracking().Include(r => r.User).Where(r => r.VenueId == v.Id).OrderByDescending(r => r.CreatedAt).ToListAsync();
        var ids = Reviews.Select(r => r.EventId).Distinct().ToList();
        ReviewEvents = await Db.Events.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id);
        return Page();
    }
}
