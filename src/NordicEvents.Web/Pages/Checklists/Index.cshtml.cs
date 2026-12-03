using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Checklists;

// Checklists - starting tasks (the Node app's Checklists page and routes/checklists.js): the steps that become tasks when
// an event is created. Everyone can read them; admins and event managers change them. New events always get the
// latest steps; events already created keep their tasks.
public class IndexModel(AppDb db) : AppPage(db)
{
    public static readonly (EventPhase Phase, string Title)[] Phases = [(EventPhase.PreEvent, "Before the event"), (EventPhase.OnSite, "During the event"), (EventPhase.PostEvent, "After the event")];

    [BindProperty(SupportsGet = true)] public string? Pick { get; set; }
    [BindProperty(SupportsGet = true)] public string? Step { get; set; } // the step being edited (opens its panel; without JavaScript too)
    [BindProperty(SupportsGet = true)] public string? Saved { get; set; } // the step just added or saved, shown highlighted

    public List<ChecklistTemplate> All { get; private set; } = [];
    public ChecklistTemplate? Current { get; private set; }
    public bool Manage => Access.CanManageEvents(Me.Role);

    public static string Timing(ChecklistTemplateItem i)
    {
        var d = Math.Abs(i.DaysFromStart);
        if (i.Phase == EventPhase.OnSite || i.DaysFromStart == 0) return "During the event";
        return $"{d} day{(d == 1 ? "" : "s")} {(i.DaysFromStart < 0 ? "before" : "after")}";
    }

    private async Task LoadAsync()
    {
        All = await Db.ChecklistTemplates.AsNoTracking().Include(t => t.Items).OrderBy(t => t.Name).ToListAsync();
        foreach (var t in All) t.Items = t.Items.OrderBy(i => i.SortOrder).ToList();
        Current = All.FirstOrDefault(t => t.Id == Pick) ?? All.FirstOrDefault();
    }

    public async Task<IActionResult> OnGetAsync() { await LoadAsync(); return Page(); }

    private IActionResult Back(string? templateId, string? problem = null, string? ok = null, string? saved = null)
    {
        if (problem is not null) TempData["Problem"] = problem; else if (ok is not null) Flash(ok);
        var url = "/checklists" + (templateId is null ? "" : "?pick=" + Uri.EscapeDataString(templateId));
        if (problem is null && saved is not null && templateId is not null) url += "&saved=" + Uri.EscapeDataString(saved);
        return Redirect(url);
    }

    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // Keep timing and phase consistent: before = days before the start, during = 0, after = days after the end
    private static int DaysFor(EventPhase phase, int days) => phase switch { EventPhase.OnSite => 0, EventPhase.PreEvent => -Math.Abs(days), _ => Math.Max(1, Math.Abs(days)) };

    // Steps are kept in timing order: before the event (furthest out first), during, after
    private async Task RenumberAsync(string templateId)
    {
        var items = await Db.ChecklistTemplateItems.Where(i => i.TemplateId == templateId).ToListAsync();
        var i = 0;
        foreach (var it in items.OrderBy(x => x.Phase).ThenBy(x => x.DaysFromStart).ThenBy(x => x.SortOrder)) it.SortOrder = i++;
        await Db.SaveChangesAsync();
    }

    public async Task<IActionResult> OnPostChecklistAsync(string? id, string? formId, string? name, string? eventType, string? description, string? copyFromId)
    {
        if (!Manage || !Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        if (Text(name) is not { } n) return Back(id, "Give the checklist a name");
        EventType? type = string.IsNullOrEmpty(eventType) ? null : Enum.TryParse<EventType>(eventType, out var t) ? t : null;
        if (!string.IsNullOrEmpty(eventType) && type is null) return Back(id, "Pick an event type");
        if (id is null)
        {
            // The form's id becomes the checklist's id: sending the form twice makes one checklist
            var newId = formId is not null && System.Text.RegularExpressions.Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Ids.New();
            if (await Db.ChecklistTemplates.AnyAsync(x => x.Id == newId)) return Back(newId);
            var c = new ChecklistTemplate { Id = newId, Name = n, EventType = type, Description = Text(description) };
            if (!string.IsNullOrEmpty(copyFromId) && await Db.ChecklistTemplates.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == copyFromId) is { } from)
                c.Items = from.Items.Select(i => new ChecklistTemplateItem { TemplateId = newId, Title = i.Title, Phase = i.Phase, Category = i.Category, DaysFromStart = i.DaysFromStart, Priority = i.Priority, SortOrder = i.SortOrder }).ToList();
            Db.ChecklistTemplates.Add(c);
            await Db.SaveChangesAsync();
            return Back(newId, ok: "Checklist created.");
        }
        var existing = await Db.ChecklistTemplates.FirstOrDefaultAsync(x => x.Id == id);
        if (existing is null) return Back(null, "That checklist no longer exists");
        existing.Name = n; existing.EventType = type; existing.Description = Text(description);
        await Db.SaveChangesAsync();
        return Back(id, ok: "Checklist saved.");
    }

    public async Task<IActionResult> OnPostDeleteChecklistAsync(string id)
    {
        if (!Manage || !Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        if (await Db.ChecklistTemplates.CountAsync() <= 1) return Back(id, "Keep at least one checklist - new events need one");
        await using var tx = await Db.Database.BeginTransactionAsync();
        var name = await Db.ChecklistTemplates.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync();
        if (name is null) return Back(null, "That checklist no longer exists");
        await Db.ChecklistTemplateItems.Where(i => i.TemplateId == id).ExecuteDeleteAsync();
        var n = await Db.ChecklistTemplates.Where(x => x.Id == id).ExecuteDeleteAsync();
        if (n > 0) { LogRemoval("ChecklistTemplate", id, name); await Db.SaveChangesAsync(); }
        await tx.CommitAsync();
        return Back(null, n == 0 ? "That checklist no longer exists" : null, "Checklist removed. Events already created keep their tasks.");
    }

    public async Task<IActionResult> OnPostStepAsync(string templateId, string? stepId, string? formId, string? title, EventPhase phase, int days, string? category, Priority priority)
    {
        if (!Manage || !Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        if (!await Db.ChecklistTemplates.AnyAsync(x => x.Id == templateId)) return Back(null, "Checklist not found");
        if (Text(title) is not { } t) return Back(templateId, "Say what needs doing");
        if (Math.Abs(days) > 730) return Back(templateId, "Timing must be a whole number of days");
        await using var tx = await Db.Database.BeginTransactionAsync();
        string savedId;
        if (stepId is null)
        {
            var newId = formId is not null && System.Text.RegularExpressions.Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Ids.New();
            if (await Db.ChecklistTemplateItems.AnyAsync(i => i.Id == newId)) return Back(templateId);
            savedId = newId;
            Db.ChecklistTemplateItems.Add(new ChecklistTemplateItem { Id = newId, TemplateId = templateId, Title = t, Phase = phase, DaysFromStart = DaysFor(phase, days), Category = Text(category), Priority = priority, SortOrder = 999 });
        }
        else
        {
            var it = await Db.ChecklistTemplateItems.FirstOrDefaultAsync(i => i.Id == stepId && i.TemplateId == templateId);
            if (it is null) return Back(templateId, "That step no longer exists");
            savedId = it.Id;
            it.Title = t; it.Phase = phase; it.DaysFromStart = DaysFor(phase, days); it.Category = Text(category); it.Priority = priority;
        }
        await Db.SaveChangesAsync();
        await RenumberAsync(templateId);
        await tx.CommitAsync();
        return Back(templateId, ok: stepId is null ? "Step added." : "Step saved.", saved: savedId);
    }

    private void LogRemoval(string entity, string id, string name) =>
        Db.Activities.Add(new() { UserId = Me.Id, Action = "deleted", Entity = entity, EntityId = id, Summary = $"Removed {name}" });

    public async Task<IActionResult> OnPostDeleteStepAsync(string templateId, string stepId)
    {
        if (!Manage || !Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        await using var tx = await Db.Database.BeginTransactionAsync();
        var step = Db.ChecklistTemplateItems.Where(i => i.Id == stepId && i.TemplateId == templateId);
        var title = await step.Select(i => i.Title).FirstOrDefaultAsync();
        var n = await step.ExecuteDeleteAsync();
        if (n > 0) { LogRemoval("ChecklistTemplateItem", stepId, title ?? "Step"); await Db.SaveChangesAsync(); }
        await tx.CommitAsync();
        return Back(templateId, n == 0 ? "That step no longer exists" : null, "Step removed. Events already created keep their tasks.");
    }
}
