using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services.Guides;

// Reads and writes an event's guides. Every write logs an Activity row.
public class GuideService(AppDb db)
{
    // Both guides of an event, made from the standard text the first time they're asked for
    public async Task<Dictionary<string, EventGuide>> EnsureAsync(Event e)
    {
        var rows = await db.EventGuides.Where(g => g.EventId == e.Id).ToListAsync();
        var missing = GuideKinds.All.Where(k => rows.All(r => r.Kind != k)).ToList();
        if (missing.Count > 0)
        {
            var full = await GuideBuilder.LoadEventAsync(db, e.Id) ?? e;
            foreach (var kind in missing)
                db.EventGuides.Add(new EventGuide { EventId = e.Id, Kind = kind, Token = GuideKinds.NewToken(), Content = GuideTemplates.Create(kind, full).ToJson() });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException) { db.ChangeTracker.Clear(); } // someone else made them at the same moment
            rows = await db.EventGuides.Where(g => g.EventId == e.Id).ToListAsync();
        }
        return rows.ToDictionary(r => r.Kind);
    }

    private void Log(string eventId, CurrentUser me, string action, string id, string summary) =>
        db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = action, Entity = "EventGuide", EntityId = id, Summary = summary });

    // Saves only if nobody else saved since `seen` (the UpdatedAt the editor was opened with); false = someone did
    public async Task<bool> SaveContentAsync(EventGuide g, GuideContent content, DateTime seen, CurrentUser me)
    {
        var json = content.Clean().ToJson();
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync();
        var n = await db.EventGuides.Where(x => x.Id == g.Id && x.UpdatedAt == seen)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.Content, json).SetProperty(r => r.UpdatedAt, now).SetProperty(r => r.UpdatedById, me.Id));
        if (n == 0) return false;
        Log(g.EventId, me, "updated", g.Id, $"Edited the {GuideKinds.Name(g.Kind).ToLowerInvariant()}");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return true;
    }

    public async Task SetEnabledAsync(EventGuide g, bool on, CurrentUser me)
    {
        if (g.Enabled == on) return;
        g.Enabled = on;
        g.UpdatedById = me.Id;
        Log(g.EventId, me, "updated", g.Id, $"{(on ? "Turned on" : "Turned off")} the {GuideKinds.Name(g.Kind).ToLowerInvariant()} link");
        await db.SaveChangesAsync();
    }

    public async Task NewLinkAsync(EventGuide g, CurrentUser me)
    {
        g.Token = GuideKinds.NewToken();
        g.UpdatedById = me.Id;
        Log(g.EventId, me, "updated", g.Id, $"Made a new {GuideKinds.Name(g.Kind).ToLowerInvariant()} link (the old one stopped working)");
        await db.SaveChangesAsync();
    }

    public async Task ResetAsync(EventGuide g, CurrentUser me)
    {
        var e = await GuideBuilder.LoadEventAsync(db, g.EventId);
        if (e is null) return;
        g.Content = GuideTemplates.Create(g.Kind, e).ToJson();
        g.UpdatedAt = DateTime.UtcNow;
        g.UpdatedById = me.Id;
        Log(g.EventId, me, "updated", g.Id, $"Reset the {GuideKinds.Name(g.Kind).ToLowerInvariant()} to the standard text");
        await db.SaveChangesAsync();
    }

    // The page itself: event data + the guide's text. fileUrl says where a stored file downloads from.
    // `draft` = text from the editor that isn't saved yet (the editor's live preview); nothing is written.
    public async Task<GuideView?> ViewAsync(EventGuide g, Func<Document, string> fileUrl, GuideContent? draft = null)
    {
        var e = await GuideBuilder.LoadEventAsync(db, g.EventId);
        if (e is null) return null;
        var content = draft?.Clean() ?? GuideContent.Parse(g.Content);
        var leadUserIds = e.Staff.Where(p => p.UserId is not null).Select(p => p.UserId!).Distinct().ToList();
        var users = g.Kind == GuideKinds.Staff
            ? await db.Users.AsNoTracking().Where(u => leadUserIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id)
            : [];
        var docIds = content.DocumentIds;
        var files = await db.DocumentFiles.AsNoTracking().Where(f => docIds.Contains(f.DocumentId))
            .Select(f => new { f.DocumentId, f.FileName, Bytes = (long)f.Data.Length }).ToListAsync();
        return GuideBuilder.Build(e, g.Kind, content, users, files.ToDictionary(f => f.DocumentId, f => (f.FileName, f.Bytes)), fileUrl, DateTime.UtcNow,
            await TravelAsync(e.VenueId));
    }

    // ── Getting there: written once on the venue, used by every guide of every event held there ──

    public async Task<VenueTravel?> TravelAsync(string? venueId) =>
        venueId is null ? null : await db.VenueGuides.AsNoTracking().Where(v => v.VenueId == venueId).Select(v => v.Content).FirstOrDefaultAsync() is { } json ? VenueTravel.Parse(json) : null;

    // The words an event's guides fill in, with what is behind each one right now
    public async Task<GuideFacts> FactsAsync(string eventId)
    {
        var e = await GuideBuilder.LoadEventAsync(db, eventId) ?? throw new InvalidOperationException("Event not found");
        return GuideFacts.For(e, await TravelAsync(e.VenueId));
    }

    public async Task SaveTravelAsync(Venue v, VenueTravel travel, CurrentUser me, string? eventId)
    {
        var json = travel.ToJson();
        var row = await db.VenueGuides.FirstOrDefaultAsync(x => x.VenueId == v.Id);
        if (row is not null && VenueTravel.Parse(row.Content).ToJson() == json) return;
        if (row is null) db.VenueGuides.Add(new VenueGuide { VenueId = v.Id, Content = json, UpdatedById = me.Id });
        else { row.Content = json; row.UpdatedAt = DateTime.UtcNow; row.UpdatedById = me.Id; }
        db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = "updated", Entity = "Venue", EntityId = v.Id, Summary = $"Updated how to get to {v.Name} (used by the delegate guide and staff handbook)" });
        await db.SaveChangesAsync();
    }

    // A stored file a guide lists for download (only files picked for that guide)
    public async Task<DocumentFile?> FileAsync(EventGuide g, string documentId)
    {
        if (!GuideContent.Parse(g.Content).DocumentIds.Contains(documentId)) return null;
        return await (from f in db.DocumentFiles.AsNoTracking()
                      join d in db.Documents.AsNoTracking() on f.DocumentId equals d.Id
                      where d.EventId == g.EventId && d.Id == documentId
                      select f).FirstOrDefaultAsync();
    }
}
