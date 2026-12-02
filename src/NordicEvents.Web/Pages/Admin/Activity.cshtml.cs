using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;

namespace NordicEvents.Web.Pages.Admin;

public class ActivityModel(AppDb db) : AppPage(db)
{
    private const int PageSize = 50;
    private static readonly string[] AccountActions = ["signed_in", "signed_out", "sign_in_failed"];
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Person { get; set; }
    [BindProperty(SupportsGet = true)] public string? Action { get; set; }
    [BindProperty(SupportsGet = true)] public string? Area { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Until { get; set; }
    [BindProperty(SupportsGet = true)] public int P { get; set; } = 1;

    public sealed record PersonOption(string Id, string Name);
    public List<PersonOption> People { get; private set; } = [];
    public List<string> Actions { get; private set; } = [];
    public List<string> Areas { get; private set; } = [];
    public List<Activity> Rows { get; private set; } = [];
    public int Total { get; private set; }
    public int PageCount => Math.Max(1, (Total + PageSize - 1) / PageSize);
    public int First => Total == 0 ? 0 : (P - 1) * PageSize + 1;
    public int Last => First == 0 ? 0 : First + Rows.Count - 1;
    public int ChangesToday { get; private set; }
    public int SignInsToday { get; private set; }
    public int ActivePeopleToday { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (Me.Role != Role.Admin || !await Db.Users.AnyAsync(u => u.Id == Me.Id && u.Active && u.Role == Role.Admin))
            return StatusCode(403);
        Response.Headers.CacheControl = "private, no-store";
        var log = Db.Activities.AsNoTracking();
        var today = log.Where(a => a.CreatedAt >= TodayUtc);
        ChangesToday = await today.CountAsync(a => !AccountActions.Contains(a.Action));
        SignInsToday = await today.CountAsync(a => a.Action == "signed_in");
        ActivePeopleToday = await today.Where(a => a.UserId != null && a.Action != "sign_in_failed").Select(a => a.UserId).Distinct().CountAsync();
        People = await Db.Users.AsNoTracking().OrderBy(u => u.Name).Select(u => new PersonOption(u.Id, u.Name)).ToListAsync();
        Actions = await log.Select(a => a.Action).Distinct().OrderBy(a => a).ToListAsync();
        Areas = await log.Select(a => a.Entity).Distinct().OrderBy(a => a).ToListAsync();
        if (Person is not null) log = log.Where(a => a.UserId == Person);
        if (Action == "account") log = log.Where(a => AccountActions.Contains(a.Action));
        else if (Action == "changes") log = log.Where(a => !AccountActions.Contains(a.Action));
        else if (Action is not null) log = log.Where(a => a.Action == Action);
        if (Area is not null) log = log.Where(a => a.Entity == Area);
        if (From is { } from) { var start = from.ToDateTime(TimeOnly.MinValue); log = log.Where(a => a.CreatedAt >= start); }
        if (Until is { } until && until < DateOnly.MaxValue) { var end = until.AddDays(1).ToDateTime(TimeOnly.MinValue); log = log.Where(a => a.CreatedAt < end); }
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var term = Q.Trim().ToLowerInvariant();
            log = log.Where(a => a.Summary.ToLower().Contains(term) || a.Entity.ToLower().Contains(term) ||
                a.User != null && a.User.Name.ToLower().Contains(term) || a.Event != null && a.Event.Name.ToLower().Contains(term));
        }
        Total = await log.CountAsync();
        P = Math.Clamp(P, 1, PageCount);
        Rows = await log.Include(a => a.User).Include(a => a.Event).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Skip((P - 1) * PageSize).Take(PageSize).ToListAsync();
        return Page();
    }

    public string Link(int page) => Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("/admin/activity", new Dictionary<string, string?>
    {
        ["q"] = Q, ["person"] = Person, ["action"] = Action, ["area"] = Area,
        ["from"] = From?.ToString("yyyy-MM-dd"), ["until"] = Until?.ToString("yyyy-MM-dd"), ["p"] = page.ToString()
    });

    public static string Tone(string action) => action switch
    {
        "created" or "signed_in" => "green", "deleted" or "sign_in_failed" => "red",
        "signed_out" => "grey", _ => "blue"
    };
}
