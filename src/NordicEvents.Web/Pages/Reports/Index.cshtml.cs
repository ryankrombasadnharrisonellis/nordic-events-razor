using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Reports;

public class IndexModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Period { get; set; }
    [BindProperty(SupportsGet = true)] public string? Brand { get; set; }
    [BindProperty(SupportsGet = true)] public EventType? Type { get; set; }
    [BindProperty(SupportsGet = true)] public string? Sort { get; set; }

    public sealed record Money(double Cost, double Revenue)
    {
        public double Result => Revenue - Cost;
        public double? Roi => Cost == 0 ? null : Result / Cost;
    }
    public sealed record Row(Event Event, EventRights Rights, PlanCalculator.Plan Plan, Money? Financials,
        int? Registered, int? CheckedIn, bool ShowsFeedback, double? Rating, int? Nps, int? PaidOrders, double? OrderRevenue, int OrdersWithoutRate);
    public List<Row> Rows { get; private set; } = [];
    public List<Brand> Brands { get; private set; } = [];
    public Row? Scorecard { get; private set; }
    public bool CanSeeMoney => Access.CanManageEvents(Me.Role) || Me.Role == Role.Finance;

    public Dictionary<string, (int Count, double Average)> HubRatings { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string? eventId)
    {
        var query = Db.Events.AsNoTracking().AsSplitQuery().Include(e => e.Brands).ThenInclude(b => b.Brand).Include(e => e.Venue)
            .Include(e => e.Tasks).Include(e => e.Attendees).Include(e => e.Staff).Include(e => e.Hotels).Include(e => e.TravelLegs)
            .Include(e => e.Exhibitors).Include(e => e.StockLines).ThenInclude(l => l.Product)
            .Include(e => e.Catering).Include(e => e.BudgetLines).Include(e => e.Kit)
            .Include(e => e.Sessions).ThenInclude(s => s.Speakers).Include(e => e.Orders).Include(e => e.Feedback)
            .AsQueryable();
        if (eventId is not null)
        {
            var e = await query.Include(x => x.Sessions).ThenInclude(s => s.Attendance).Include(x => x.Report).Include(x => x.Reviews).ThenInclude(r => r.Supplier)
                .Include(x => x.Reviews).ThenInclude(r => r.Venue).FirstOrDefaultAsync(x => x.Id == eventId || x.Slug == eventId);
            if (e is null) return NotFound();
            var eventRights = await Access.ForEventAsync(Db, Me, e.Id);
            Scorecard = Build(e, eventRights, DateTime.UtcNow);
            if (eventRights.Sees("agenda") && eventRights.Sees("attendees") && eventRights.Sees("post"))
            {
                var ratings = await (from rating in Db.Set<AttendeeHubSession>().AsNoTracking()
                                     join session in Db.Sessions on rating.SessionId equals session.Id
                                     join attendee in Db.Attendees on rating.AttendeeId equals attendee.Id
                                     where session.EventId == e.Id && attendee.EventId == e.Id && rating.Rating != null
                                     group rating by rating.SessionId into g
                                     select new { Id = g.Key, Count = g.Count(), Average = g.Average(r => (double)r.Rating!.Value) }).ToListAsync();
                HubRatings = ratings.ToDictionary(r => r.Id, r => (r.Count, r.Average));
            }
            ViewData["Title"] = "Event scorecard";
            ViewData["Subtitle"] = e.Name;
            return Page();
        }

        Brands = await Db.Brands.AsNoTracking().OrderBy(b => b.Name).ToListAsync();
        var now = DateTime.UtcNow;
        query = query.Where(e => e.Status != EventStatus.Cancelled);
        if (Period == "finished") query = query.Where(e => e.EndDate < now);
        if (Period == "upcoming") query = query.Where(e => e.EndDate >= now);
        if (Brand is not null) query = query.Where(e => e.Brands.Any(b => b.BrandId == Brand));
        if (Type.HasValue) query = query.Where(e => e.Type == Type);
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var term = Q.Trim().ToLowerInvariant();
            query = query.Where(e => e.Name.ToLower().Contains(term) || e.City != null && e.City.ToLower().Contains(term) ||
                e.Country != null && e.Country.ToLower().Contains(term));
        }
        var events = await query.OrderByDescending(e => e.StartDate).ThenBy(e => e.Id).ToListAsync();
        var rights = await Access.MapAsync(Db, Me);
        var rows = events.Select(e => Build(e, rights(e.Id), now));
        if (Period != "all") rows = rows.Where(r => (r.Registered ?? 0) > 0 || r.Rating.HasValue ||
            (r.PaidOrders ?? 0) > 0 || r.Financials is { } m && (m.Cost != 0 || m.Revenue != 0));
        Rows = (Sort switch
        {
            "roi" when CanSeeMoney => rows.OrderByDescending(r => r.Financials?.Roi),
            "attendance" => rows.OrderByDescending(r => r.CheckedIn),
            _ => rows
        }).ToList();
        return Page();
    }

    private Row Build(Event e, EventRights rights, DateTime now)
    {
        var plan = PlanCalculator.Compute(e, now);
        var attendance = rights.Sees("attendees");
        var post = rights.Sees("post");
        var sales = rights.Sees("sales");
        var paid = e.Orders.Where(o => o.Status is OrderStatus.Paid or OrderStatus.SyncedToVms).ToList();
        var orderRates = paid.Select(o => (o.Total, Rate: PlanCalculator.FxRate(e, o.Currency))).ToList();
        var orders = orderRates.Sum(o => (double)o.Total * (o.Rate ?? 0));
        var revenue = plan.Budget.RevenueExcl + (sales ? orders : 0);
        Money? money = CanSeeMoney && rights.Money ? new(plan.Budget.TotalCost, revenue) : null;
        var nps = post ? e.Feedback.Where(f => f.Nps.HasValue).ToList() : [];
        return new(e, rights, plan, money, attendance ? plan.Overview.Registered : null,
            attendance ? e.Attendees.Count(a => a.Status == RegistrationStatus.CheckedIn || a.CheckedInAt.HasValue) : null,
            post,
            post && e.Feedback.Count > 0 ? e.Feedback.Average(f => f.Rating) : null,
            nps.Count > 0 ? (int)Math.Round((nps.Count(f => f.Nps >= 9) - nps.Count(f => f.Nps <= 6)) * 100.0 / nps.Count) : null,
            sales ? paid.Count : null, money is not null && sales ? orders : null,
            money is not null && sales ? orderRates.Count(o => !o.Rate.HasValue) : 0);
    }

    public static string Percent(double? value) => value.HasValue ? $"{value:P0}" : "—";
    public static string Cash(double? amount, string currency) => amount.HasValue ? Fmt.Money((decimal)amount.Value, currency, 2) : "—";
}
