using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Events;

// Printable name badges (the Node app's plan/Badges.jsx): A6, four to an A4 sheet. The QR code holds only the badge
// code - random, nothing about the person in it. Pick, print, then mark them printed.
public class BadgesModel(AppDb db) : AppPage(db)
{
    public static readonly (string Key, string Label)[] Views = [("todo", "Not printed yet"), ("in", "Checked in"), ("walkin", "Walk-ins"), ("all", "Everyone")];
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? View { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public List<string> Ids { get; set; } = [];

    public Event Event { get; private set; } = null!;
    public List<Attendee> Rows { get; private set; } = [];
    public HashSet<string> Picked { get; private set; } = [];
    public bool CanMark { get; private set; }

    private async Task<IActionResult?> LoadAsync()
    {
        var e = await Db.Events.AsNoTracking().Include(x => x.Brands).ThenInclude(b => b.Brand).Include(x => x.Attendees).FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        if (!rights.Sees("attendees")) return StatusCode(StatusCodes.Status403Forbidden);
        CanMark = Access.CanEdit(Me.Role) && Access.CanCheckIn(Me, rights);
        Picked = Ids.Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet();
        var view = View ?? (Picked.Count > 0 ? "picked" : "todo");
        View = view;
        var q = (Q ?? "").Trim();
        Rows = e.Attendees
            .Where(a => a.Status != RegistrationStatus.Cancelled && a.Payment is not (PaymentStatus.Cancelled or PaymentStatus.RecordingsOnly) && a.BadgeCode is not null)
            .Where(a => view switch { "picked" => Picked.Contains(a.Id), "in" => a.Status == RegistrationStatus.CheckedIn, "walkin" => a.IsWalkIn, "all" => true, _ => a.BadgePrinted != YesNoTbc.Yes })
            .Where(a => q.Length == 0 || $"{a.FirstName} {a.LastName} {a.BadgeName} {a.Organisation} {a.Email}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.LastName).ThenBy(a => a.FirstName).ToList();
        return null;
    }

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ?? Page();

    public async Task<IActionResult> OnPostPrintedAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        if (!CanMark) return StatusCode(StatusCodes.Status403Forbidden);
        if (Picked.Count == 0) { TempData["Problem"] = "Pick the badges that printed"; return Redirect($"/events/{Event.Id}/badges"); }
        var ids = Picked.Take(2000).ToList();
        await using var tx = await Db.Database.BeginTransactionAsync();
        var n = await Db.Attendees.Where(a => ids.Contains(a.Id) && a.EventId == Event.Id && a.BadgePrinted != YesNoTbc.Yes)
            .ExecuteUpdateAsync(x => x.SetProperty(a => a.BadgePrinted, YesNoTbc.Yes));
        if (n > 0)
        {
            Db.Activities.Add(new Activity { EventId = Event.Id, UserId = Me.Id, Action = "updated", Entity = "Attendee", Summary = $"Printed {n} name badge{(n == 1 ? "" : "s")}" });
            await Db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        Flash($"{n} badge{(n == 1 ? "" : "s")} marked as printed.");
        return Redirect($"/events/{Event.Id}/badges");
    }
}
