using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;

namespace NordicEvents.Web.Pages.Suppliers;

// One supplier: contacts, ratings from after each event, and everything we've done with them, event by event
// (Node: GET /suppliers/:id + SupplierPage). Money only where this person may see it on that event.
public class SupplierModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public Supplier S { get; private set; } = null!;
    public List<SupplierDirectory.EventUse> Uses { get; private set; } = [];
    public List<Review> Reviews { get; private set; } = [];
    public bool SeesMoney => SupplierDirectory.SeesMoney(Me);
    public double? ReviewAvg => Reviews.Count > 0 ? Reviews.Average(r => r.Rating) : null;

    public async Task<IActionResult> OnGetAsync()
    {
        var s = await Db.Suppliers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
        if (s is null) return NotFound();
        S = s;
        Uses = (await SupplierDirectory.UsesAsync(Db, Me, [s.Id])).GetValueOrDefault(s.Id, []);
        Reviews = await Db.Reviews.AsNoTracking().Include(r => r.User).Where(r => r.SupplierId == s.Id).OrderByDescending(r => r.CreatedAt).ToListAsync();
        await ReviewEventsAsync(Db, Reviews);
        return Page();
    }

    // The events the reviews were written for (name, date)
    public Dictionary<string, Event> ReviewEvents { get; private set; } = [];
    private async Task ReviewEventsAsync(AppDb db, List<Review> reviews)
    {
        var ids = reviews.Select(r => r.EventId).Distinct().ToList();
        ReviewEvents = await db.Events.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id);
    }
}
