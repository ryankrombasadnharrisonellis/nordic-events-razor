using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Events;

// Event desk (the Node app's plan/EventDesk.jsx): the screen staff use at the venue on a tablet or laptop.
// Scan a badge (handheld scanner = keyboard, the camera, or a typed code) or find someone by name; Arrivals and
// Session attendance are kept apart. Every action goes through the device's queue (wwwroot/js/desk.js) and
// POST /events/{id}/desk (Services/DeskService.cs). The side panels are for the chosen day, in the event's time zone.
public class DeskModel(AppDb db, IAntiforgery antiforgery) : AppPage(db)
{
    private static readonly SessionType[] Talks = [SessionType.Keynote, SessionType.Talk, SessionType.Panel, SessionType.Workshop, SessionType.Demo];
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? Day { get; set; }

    public Event Event { get; private set; } = null!;
    public EventRights Rights { get; private set; } = null!;
    public bool CanAct { get; private set; }
    public List<string> Days { get; private set; } = [];
    public string Today { get; private set; } = "";
    public List<Session> DaySessions { get; private set; } = [];
    public List<(TravelLeg Leg, string Name)> Arriving { get; private set; } = [];
    public List<CateringOrder> Meals { get; private set; } = [];
    public string DataJson { get; private set; } = "{}";
    public string Token { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync()
    {
        var e = await Db.Events.AsNoTracking().AsSplitQuery().Include(x => x.Brands).ThenInclude(b => b.Brand).Include(x => x.Venue).Include(x => x.Owner)
            .Include(x => x.Attendees).Include(x => x.Sessions).ThenInclude(s => s.Speakers).ThenInclude(sp => sp.Speaker).Include(x => x.Sessions).ThenInclude(s => s.Attendance)
            .Include(x => x.TravelLegs).Include(x => x.Staff).Include(x => x.Catering).ThenInclude(c => c.Supplier)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        Rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!Rights.Sees("attendees")) return StatusCode(StatusCodes.Status403Forbidden);
        CanAct = DeskService.Refused(Me, Rights) is null;
        var tz = e.Timezone;
        Days = PlanCalculator.EventDays(e).Concat(e.Sessions.Select(s => Tz.DayKey(s.StartsAt, tz))).Distinct().Order().ToList();
        Today = Tz.Today(tz);
        Day = Days.Contains(Day ?? "") ? Day : Days.Contains(Today) ? Today : Days.FirstOrDefault(k => string.CompareOrdinal(k, Today) > 0) ?? Days.FirstOrDefault() ?? Today;
        DaySessions = e.Sessions.Where(s => Tz.DayKey(s.StartsAt, tz) == Day).OrderBy(s => s.StartsAt).ToList();
        if (Rights.Sees("staff"))
            Arriving = e.TravelLegs.Where(l => l.ArriveAt is { } t && Tz.DayKey(t, tz) == Day).OrderBy(l => l.ArriveAt)
                .Select(l => (l, e.Staff.FirstOrDefault(p => p.Id == l.PersonId)?.Name ?? "Team member")).ToList();
        if (Rights.Sees("food")) Meals = e.Catering.Where(c => c.Date.ToString("yyyy-MM-dd", NordicEvents.Web.Records.Values.Inv) == Day).ToList();

        var attendanceSessions = DaySessions.Where(s => Talks.Contains(s.Type) || s.CpdPoints is > 0).ToList();
        DataJson = JsonSerializer.Serialize(new
        {
            eventId = e.Id, timezone = tz, day = Day, currency = e.Currency, canAct = CanAct, money = Rights.Money,
            attendees = e.Attendees.OrderBy(a => a.LastName).ThenBy(a => a.FirstName).Select(a => DeskService.Shown(a, Rights.Money)),
            sessions = attendanceSessions.Select(s => new
            {
                s.Id, s.Title, s.Room, s.StartsAt, s.EndsAt, s.CpdPoints, s.Capacity,
                attendance = s.Attendance.Select(x => new { x.AttendeeId, x.ScannedAt, x.ScannedBy }),
            }),
        }, Json.Options);
        Token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken ?? "";
        return Page();
    }
}
