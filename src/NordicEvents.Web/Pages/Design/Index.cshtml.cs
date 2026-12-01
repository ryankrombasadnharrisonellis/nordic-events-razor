using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Design;

public class IndexModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? EventId { get; set; }
    [BindProperty(SupportsGet = true)] public string? ItemId { get; set; }
    [BindProperty(SupportsGet = true)] public bool IncludeClosed { get; set; }
    public sealed record Card(DesignJob Job, string? PictureId);
    public List<Card> Rows { get; private set; } = [];
    public List<Event> Events { get; private set; } = [];
    public bool CanCreate => Access.CanEdit(Me.Role);
    public Func<string, EventRights> Rights { get; private set; } = _ => Access.From(Role.Viewer, null);
    public bool CanEdit(DesignJob job) => MaterialsService.CanChangeEvent(job.EventId, Me, Rights);

    public async Task OnGetAsync()
    {
        Rights = await Access.MapAsync(Db, Me);
        var all = await Db.DesignJobs.AsNoTracking().Include(j => j.Event).Include(j => j.CatalogueItem)
            .OrderBy(j => j.NeededBy == null).ThenBy(j => j.NeededBy).ThenByDescending(j => j.CreatedAt)
            .Select(j => new Card(j, j.Attachments.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => a.Id).FirstOrDefault())).ToListAsync();
        var visible = all.Where(x => MaterialsService.CanSeeEvent(x.Job.EventId, Rights)).ToList();
        Events = visible.Select(x => x.Job.Event).OfType<Event>().DistinctBy(e => e.Id).OrderBy(e => e.Name).ToList();
        Rows = visible.Where(x => (IncludeClosed || x.Job.Status != DesignJobStatus.NotNow) &&
            (EventId is null || x.Job.EventId == EventId) && (ItemId is null || x.Job.CatalogueItemId == ItemId) &&
            (string.IsNullOrWhiteSpace(Q) || string.Join(' ', x.Job.Title, x.Job.Type, x.Job.Markets, x.Job.AssignedTo, x.Job.Event?.Name)
                .Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public async Task<IActionResult> OnPostStatusAsync(string jobId, DesignJobStatus status)
    {
        if (!ModelState.IsValid || !DesignRules.Statuses.Contains(status)) return BadRequest();
        await using var tx = await Db.Database.BeginTransactionAsync();
        await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"DesignJob\" WHERE id = {jobId} FOR UPDATE");
        var job = await Db.DesignJobs.FindAsync(jobId);
        if (job is null) return NotFound();
        var rights = await Access.MapAsync(Db, Me);
        if (!MaterialsService.CanChangeEvent(job.EventId, Me, rights)) return StatusCode(403);
        if (job.Status != status)
        {
            job.Status = status;
            job.UpdatedAt = DateTime.UtcNow;
            Db.Activities.Add(new() { UserId = Me.Id, EventId = job.EventId, Entity = "DesignJob", EntityId = job.Id, Action = "updated",
                Summary = $"{job.Title} moved to {DesignRules.StatusLabel(status)}" });
            await Db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return RedirectToPage(new { Q, EventId, ItemId, IncludeClosed });
    }
}
