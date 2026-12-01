using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Catalogue;

// Dispatch & returns (Node: Warehouse.jsx + GET /warehouse): events with materials to send, ordered by ship-by, and
// events with materials still out, ordered by return-by. Each opens the event's Event materials tab.
public class WarehouseModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Queue { get; set; }
    [BindProperty(SupportsGet = true)] public bool Late { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    public sealed record Job(Event Event, DateTime ShipBy, DateTime ReturnBy, int Lines, int Pieces, int OpenDesignJobs);
    public List<Job> ToSend { get; private set; } = [];
    public List<Job> Out { get; private set; } = [];
    public bool Outbound => Queue != "out";
    public List<Job> Current => Outbound ? ToSend : Out;
    public DateTime Due(Job j) => Outbound ? j.ShipBy : j.ReturnBy;
    public int Overdue => Current.Count(j => DaysFromToday(Due(j)) < 0);
    public List<Job> Visible => Current.Where(j => (!Late || DaysFromToday(Due(j)) < 0)
        && $"{j.Event.Name} {j.Event.City} {j.Event.Country}".Contains((Q ?? "").Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    public static int DaysFromToday(DateTime d) => (int)(d.Date - DateTime.UtcNow.Date).TotalDays;

    public async Task OnGetAsync()
    {
        var live = MaterialBookings.Live;
        var events = await Db.Events.AsNoTracking().Where(e => Db.Kit.Any(k => k.EventId == e.Id && live.Contains(k.Status))).ToListAsync();
        var ids = events.Select(e => e.Id).ToList();
        var kit = await Db.Kit.AsNoTracking().Where(k => ids.Contains(k.EventId) && live.Contains(k.Status)).ToListAsync();
        var jobs = await Db.DesignJobs.AsNoTracking().Where(j => j.EventId != null && ids.Contains(j.EventId) && DesignRules.Open.Contains(j.Status)).GroupBy(j => j.EventId!).Select(g => new { g.Key, n = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.n);
        Job Summary(Event e, List<EventKitItem> lines)
        {
            var (from, to) = MaterialBookings.WindowOf(e);
            return new Job(e, from, to, lines.Count, lines.Sum(k => k.Quantity), jobs.GetValueOrDefault(e.Id));
        }
        ToSend = events.Where(e => e.Status != EventStatus.Cancelled).Select(e => (e, lines: kit.Where(k => k.EventId == e.Id && MaterialBookings.Planned.Contains(k.Status)).ToList()))
            .Where(x => x.lines.Count > 0).Select(x => Summary(x.e, x.lines)).OrderBy(j => j.ShipBy).ToList();
        Out = events.Select(e => (e, lines: kit.Where(k => k.EventId == e.Id && MaterialBookings.Out.Contains(k.Status)).ToList()))
            .Where(x => x.lines.Count > 0).Select(x => Summary(x.e, x.lines)).OrderBy(j => j.ReturnBy).ToList();
    }
}
