using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Design;

public class PictureModel(AppDb db) : AppPage(db)
{
    internal static readonly string[] ImageTypes = ["image/jpeg", "image/png", "image/gif", "image/webp", "image/heic", "image/heif"];

    public async Task<IActionResult> OnGetAsync(string id, bool download)
    {
        var row = await (from a in Db.DesignAttachments.AsNoTracking()
                         join j in Db.DesignJobs.AsNoTracking() on a.JobId equals j.Id
                         where a.Id == id select new { a, j.EventId }).FirstOrDefaultAsync();
        if (row is null) return NotFound();
        if (row.EventId is { } e && !(await Access.ForEventAsync(Db, Me, e)).Sees("kit")) return StatusCode(403);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        if (!ImageTypes.Contains(row.a.MimeType) || download) return File(row.a.Data, "application/octet-stream", row.a.FileName);
        return File(row.a.Data, row.a.MimeType);
    }
}
