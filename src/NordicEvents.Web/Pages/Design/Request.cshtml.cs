using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;

namespace NordicEvents.Web.Pages.Design;

[RequestSizeLimit(72L * 1024 * 1024)]
public class RequestModel(AppDb db) : AppPage(db)
{
    private const int MaxFiles = 8;
    private const int MaxBytes = 8 * 1024 * 1024;
    [BindProperty(SupportsGet = true)] public string? Id { get; set; }
    [BindProperty] public string? NewId { get; set; }
    [BindProperty] public Fields Form { get; set; } = new();
    [BindProperty] public List<IFormFile> Pictures { get; set; } = [];
    public sealed class Fields
    {
        public string? Title { get; set; }
        public string Type { get; set; } = "Other";
        public DesignJobStatus Status { get; set; }
        public string? EventId { get; set; }
        public string? CatalogueItemId { get; set; }
        public string? Markets { get; set; }
        public int? Copies { get; set; }
        public DateOnly? NeededBy { get; set; }
        public string? AssignedTo { get; set; }
        public string? Notes { get; set; }
    }

    public sealed record Picture(string Id, string Name);
    public DesignJob? Job { get; private set; }
    public List<Event> Events { get; private set; } = [];
    public List<Picture> Attachments { get; private set; } = [];
    public bool CanEdit { get; private set; }

    private async Task<IActionResult?> LoadAsync()
    {
        var rights = await Access.MapAsync(Db, Me);
        if (Id is not null)
        {
            Job = await Db.DesignJobs.AsNoTracking().Include(j => j.Event).Include(j => j.CatalogueItem).FirstOrDefaultAsync(j => j.Id == Id);
            if (Job is null) return NotFound();
            if (!MaterialsService.CanSeeEvent(Job.EventId, rights)) return StatusCode(403);
            Attachments = await Db.DesignAttachments.AsNoTracking().Where(a => a.JobId == Id).OrderBy(a => a.CreatedAt)
                .Select(a => new Picture(a.Id, a.FileName)).ToListAsync();
        }
        CanEdit = MaterialsService.CanChangeEvent(Job?.EventId, Me, rights);
        if (Job is null && !CanEdit) return StatusCode(403);
        if (CanEdit)
        {
            Events = (await Db.Events.AsNoTracking().Where(e => e.Status != EventStatus.Cancelled || e.Id == (Job == null ? null : Job.EventId))
                .OrderByDescending(e => e.StartDate).ToListAsync()).Where(e => MaterialsService.CanChangeEvent(e.Id, Me, rights)).ToList();
        }
        return null;
    }

    public async Task<IActionResult> OnGetAsync(string? eventId, string? itemId)
    {
        var error = await LoadAsync();
        if (error is not null) return error;
        if (Job is { } j)
        {
            Form = new()
            {
                Title = j.Title, Type = j.Type, Status = j.Status, EventId = j.EventId, CatalogueItemId = j.CatalogueItemId,
                Markets = j.Markets, Copies = j.Copies, NeededBy = j.NeededBy is { } day ? DateOnly.FromDateTime(day) : null,
                Notes = j.Notes, AssignedTo = j.AssignedTo
            };
        }
        else
        {
            NewId = Ids.New();
            if (Events.Any(e => e.Id == eventId)) Form.EventId = eventId;
            if (itemId is not null)
            {
                var item = await Db.CatalogueItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId);
                if (item is not null) { Form.CatalogueItemId = item.Id; Form.Title = item.Name; Form.Type = DesignRules.Types[0]; }
            }
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? action, string? pictureId)
    {
        var error = await LoadAsync();
        if (error is not null) return error;
        if (!CanEdit) return StatusCode(403);
        if (!ModelState.IsValid) return Page();
        try
        {
            var requestedId = Id ?? NewId;
            if (requestedId is null || requestedId.Length != 25 || requestedId.Any(c => !char.IsAsciiLetterOrDigit(c)))
                return BadRequest();
            var files = new List<DesignAttachment>();
            if (action is null)
            {
                if (Pictures.Count > MaxFiles) throw new UserError($"Attach up to {MaxFiles} pictures.");
                foreach (var file in Pictures) files.Add(await ReadPictureAsync(file));
            }
            await using var tx = await Db.Database.BeginTransactionAsync();
            await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(862914, hashtext({requestedId}))");
            await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"DesignJob\" WHERE id = {requestedId} FOR UPDATE");
            var job = await Db.DesignJobs.FindAsync(requestedId);
            var rights = await Access.MapAsync(Db, Me);
            if (job is not null && !MaterialsService.CanChangeEvent(job.EventId, Me, rights)) return StatusCode(403);
            if (Id is null && job is not null) return Redirect($"/design/{job.Id}");
            if (Id is not null && job is null) return NotFound();
            if (action == "delete" && job is not null)
            {
                Db.DesignAttachments.RemoveRange(await Db.DesignAttachments.Where(a => a.JobId == job.Id).ToListAsync());
                Db.DesignJobs.Remove(job);
                Log(job, "deleted", $"Deleted design request {job.Title}");
            }
            else if (action == "picture" && job is not null)
            {
                var picture = await Db.DesignAttachments.FirstOrDefaultAsync(a => a.JobId == job.Id && a.Id == pictureId);
                if (picture is null) return NotFound();
                Db.DesignAttachments.Remove(picture);
                Log(job, "updated", $"Removed a picture from {job.Title}");
            }
            else if (action is null)
            {
                if (!MaterialsService.CanChangeEvent(Form.EventId, Me, rights)) return StatusCode(403);
                if (Form.EventId is not null && !Events.Any(e => e.Id == Form.EventId)) throw new UserError("Choose an available event.");
                if (Clean(Form.Title, 160) is not { } title) throw new UserError("Enter a short title for the request.");
                if (!DesignRules.Types.Contains(Form.Type) && Form.Type != job?.Type) throw new UserError("Choose a request type.");
                if (!DesignRules.Statuses.Contains(Form.Status)) throw new UserError("Choose a status.");
                if (Form.Copies is <= 0 or > 100000) throw new UserError("Enter between 1 and 100,000 copies.");
                if (Form.CatalogueItemId is { } item && !await Db.CatalogueItems.AnyAsync(i => i.Id == item)) throw new UserError("That catalogue item no longer exists.");
                var existing = await Db.DesignAttachments.CountAsync(a => a.JobId == requestedId);
                if (existing + files.Count > MaxFiles) throw new UserError($"A request can have up to {MaxFiles} pictures.");
                var created = job is null;
                if (job is null) Db.DesignJobs.Add(job = new DesignJob { Id = requestedId, RequestedById = Me.Id });
                job.Title = title; job.Type = Form.Type; job.Status = Form.Status; job.EventId = Form.EventId;
                job.CatalogueItemId = Form.CatalogueItemId; job.Markets = Clean(Form.Markets, 200); job.Copies = Form.Copies;
                job.NeededBy = Form.NeededBy?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                job.Notes = Clean(Form.Notes, 5000); job.AssignedTo = Clean(Form.AssignedTo, 160); job.UpdatedAt = DateTime.UtcNow;
                foreach (var file in files) { file.JobId = job.Id; file.UploadedById = Me.Id; job.Attachments.Add(file); }
                Log(job, created ? "created" : "updated", $"Saved design request {job.Title}");
            }
            else return BadRequest();

            await Db.SaveChangesAsync();
            await tx.CommitAsync();
            Flash(action == "delete" ? "Design request deleted." : action == "picture" ? "Picture removed." : "Design request saved.");
            return Redirect(action == "delete" ? "/design" : $"/design/{requestedId}");
        }
        catch (UserError problem)
        {
            ModelState.AddModelError("", problem.Message);
            return Page();
        }
    }

    private void Log(DesignJob j, string action, string summary) =>
        Db.Activities.Add(new() { UserId = Me.Id, EventId = j.EventId, Entity = "DesignJob", EntityId = j.Id, Action = action, Summary = summary });

    private static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed[..Math.Min(max, trimmed.Length)];
    }

    private async Task<DesignAttachment> ReadPictureAsync(IFormFile file)
    {
        if (file.Length is <= 0 or > MaxBytes) throw new UserError("Choose pictures smaller than 8 MB each.");
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, HttpContext.RequestAborted);
        var bytes = buffer.ToArray();
        var type = bytes switch
        {
            [0xff, 0xd8, 0xff, ..] => "image/jpeg",
            [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..] => "image/png",
            [0x47, 0x49, 0x46, 0x38, 0x37 or 0x39, 0x61, ..] => "image/gif",
            [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
            _ => throw new UserError("Choose a JPG, PNG, GIF or WebP picture."),
        };
        var filename = Clean(Path.GetFileName(file.FileName.Replace('\\', '/')), 120) ?? "Picture";
        return new() { FileName = filename, MimeType = type, Size = bytes.Length, Data = bytes };
    }
}
