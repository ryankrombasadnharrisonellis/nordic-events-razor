using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;

namespace NordicEvents.Web.Pages.Suppliers;

// Suppliers & venues: the directory every event picks from. Suppliers show the events they worked on and what we
// spent with them (catering and budget lines); venues show the events held there and the practical details.
public class IndexModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Cat { get; set; }
    [BindProperty(SupportsGet = true)] public string? Country { get; set; }
    [BindProperty(SupportsGet = true)] public bool Preferred { get; set; }

    public sealed record SupplierRow(Supplier Supplier, List<SupplierDirectory.EventUse> Uses, double? ReviewAvg, int ReviewCount);
    public sealed record VenueRow(Venue Venue, List<Event> Events, double? ReviewAvg, int ReviewCount);
    public List<SupplierRow> Suppliers { get; private set; } = [];
    public List<VenueRow> Venues { get; private set; } = [];
    public bool VenuesTab => Tab == "venues";

    public async Task OnGetAsync()
    {
        var reviews = await Db.Reviews.AsNoTracking().ToListAsync();
        var uses = await SupplierDirectory.UsesAsync(Db, Me);
        Suppliers = (await Db.Suppliers.AsNoTracking().OrderByDescending(s => s.Preferred).ThenBy(s => s.Name).ToListAsync())
            .Where(s => !SupplierDirectory.IsCarrier(s))
            .Select(s => { var r = reviews.Where(x => x.SupplierId == s.Id).ToList(); return new SupplierRow(s, uses.GetValueOrDefault(s.Id, []), r.Count > 0 ? r.Average(x => x.Rating) : null, r.Count); }).ToList();
        var events = await Db.Events.AsNoTracking().Where(e => e.VenueId != null).OrderByDescending(e => e.StartDate).ToListAsync();
        Venues = (await Db.Venues.AsNoTracking().OrderBy(v => v.Country).ThenBy(v => v.City).ThenBy(v => v.Name).ToListAsync())
            .Select(v => { var r = reviews.Where(x => x.VenueId == v.Id).ToList(); return new VenueRow(v, events.Where(e => e.VenueId == v.Id).ToList(), r.Count > 0 ? r.Average(x => x.Rating) : null, r.Count); }).ToList();
    }

    public IEnumerable<SupplierRow> ShownSuppliers()
    {
        var q = (Q ?? "").Trim();
        return Suppliers.Where(r => (string.IsNullOrEmpty(Cat) || r.Supplier.Category == Cat) && (!Preferred || r.Supplier.Preferred)
            && (q.Length == 0 || string.Join(' ', new[] { r.Supplier.Name, r.Supplier.Services, r.Supplier.ContactName, r.Supplier.City, r.Supplier.Country, r.Supplier.Email }).Contains(q, StringComparison.OrdinalIgnoreCase)));
    }

    public IEnumerable<VenueRow> ShownVenues()
    {
        var q = (Q ?? "").Trim();
        return Venues.Where(r => (string.IsNullOrEmpty(Country) || r.Venue.Country == Country)
            && (q.Length == 0 || string.Join(' ', new[] { r.Venue.Name, r.Venue.City, r.Venue.Address, r.Venue.ContactName }).Contains(q, StringComparison.OrdinalIgnoreCase)));
    }
}
