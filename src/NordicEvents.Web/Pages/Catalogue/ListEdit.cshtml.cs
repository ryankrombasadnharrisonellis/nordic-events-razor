using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;

namespace NordicEvents.Web.Pages.Catalogue;

// New printable list (empty or a copy of another) at /catalogue/lists/new, or change one's name, event and notes
// at /catalogue/lists/{id}/edit; deleting a list keeps the catalogue items. Node: /catalogue-lists routes.
public class ListEditModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Id { get; set; }
    // From the catalogue's "Plan for an event" panel: the new list starts as that event's, and Back returns there
    [BindProperty(SupportsGet = true)] public string? EventId { get; set; }
    public bool FromCatalogue => L is null && !string.IsNullOrEmpty(EventId);
    public CatalogueList? L { get; private set; }
    public string FormId { get; private set; } = Ids.New();
    public Dictionary<string, string[]> Values { get; private set; } = [];
    public Dictionary<string, string> Errors { get; private set; } = [];
    private List<Event> events = [];
    private List<CatalogueList> lists = [];

    public Field[] Fields =>
    [
        new() { Name = "name", Label = "Name", Required = true, Wide = true, Placeholder = "e.g. Roadshow van - everything, Registration desk box" },
        new() { Name = "eventId", Label = "For an event (optional)", Type = FieldType.Ref, Placeholder = "Not for one event", Options = events.Select(e => new Opt(e.Id, e.Name)).ToArray() },
        .. L is null ? new Field[] { new() { Name = "copyFromId", Label = "Start from", Type = FieldType.Ref, Local = true, Placeholder = "An empty list", Options = lists.Select(l => new Opt(l.Id, $"A copy of \"{l.Name}\"")).ToArray() } } : [],
        new() { Name = "notes", Label = "Notes (printed at the top)", Type = FieldType.Textarea, Wide = true },
    ];

    private async Task<IActionResult?> LoadAsync()
    {
        if (!CatalogueShared.MayEdit(Me)) return StatusCode(StatusCodes.Status403Forbidden);
        if (!string.IsNullOrEmpty(Id))
        {
            L = await Db.CatalogueLists.FirstOrDefaultAsync(l => l.Id == Id);
            if (L is null) return NotFound();
        }
        events = (await CatalogueShared.UpcomingAsync(Db)).Concat(await Db.Events.AsNoTracking().Where(e => L != null && e.Id == L.EventId).ToListAsync())
            .DistinctBy(e => e.Id).ToList();
        lists = await Db.CatalogueLists.AsNoTracking().OrderByDescending(l => l.UpdatedAt).ToListAsync();
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        Values = SimpleForm.Values(Fields, L);
        if (L is null && events.FirstOrDefault(e => e.Id == EventId) is { } forEvent)
        {
            Values["eventId"] = [forEvent.Id];
            Values["name"] = [$"{forEvent.Name} - packing"];
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? formId, string? copyFromId)
    {
        if (await LoadAsync() is { } stop) return stop;
        var (data, errors) = SimpleForm.Parse(Fields, Request.Form);
        if (errors.ContainsKey("name")) errors["name"] = "Give the list a name";
        if (data.GetValueOrDefault("name") is string n) data["name"] = n[..Math.Min(n.Length, 160)];
        if (data.GetValueOrDefault("notes") is string t) data["notes"] = t[..Math.Min(t.Length, 2000)];
        if (data.GetValueOrDefault("eventId") is string ev && !await Db.Events.AnyAsync(e => e.Id == ev)) errors["eventId"] = "That event no longer exists";
        if (errors.Count > 0)
        {
            Errors = errors;
            Values = SimpleForm.Posted(Fields, Request.Form);
            if (formId is not null) FormId = formId;
            return Page();
        }
        if (L is null)
        {
            // The form's id becomes the list's id: sending the form twice makes one list
            var id = formId is not null && Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Ids.New();
            if (await Db.CatalogueLists.AnyAsync(l => l.Id == id)) return Redirect($"/catalogue/lists/{id}");
            var list = new CatalogueList { Id = id, CreatedById = Me.Id };
            RecordService.Apply(list, data);
            var from = string.IsNullOrEmpty(copyFromId) ? null : await Db.CatalogueLists.AsNoTracking().Include(l => l.Items).FirstOrDefaultAsync(l => l.Id == copyFromId);
            foreach (var x in from?.Items ?? []) list.Items.Add(new CatalogueListItem { ListId = id, CatalogueItemId = x.CatalogueItemId, Quantity = x.Quantity, Note = x.Note, SortOrder = x.SortOrder });
            Db.CatalogueLists.Add(list);
            Db.Activities.Add(new Activity { EventId = list.EventId, UserId = Me.Id, Action = "created", Entity = "CatalogueList", EntityId = id, Summary = $"Made the list \"{list.Name}\"" });
            await Db.SaveChangesAsync();
            Flash(list.Items.Count > 0 ? $"List made with {list.Items.Count} items from \"{from!.Name}\"." : "List made. Add items from the catalogue.");
            return Redirect(list.Items.Count > 0 ? $"/catalogue/lists/{id}" : $"/catalogue?list={id}");
        }
        var before = RecordService.Snapshot(L);
        RecordService.Apply(L, data);
        if (SimpleForm.Changed(L, before)) { await Db.SaveChangesAsync(); Flash("List saved."); }
        else Flash("Nothing to change.");
        return Redirect($"/catalogue/lists/{L.Id}");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        if (L is null) return NotFound();
        if (await Db.CatalogueLists.Where(l => l.Id == L.Id).ExecuteDeleteAsync() > 0)
        {
            Db.Entry(L).State = EntityState.Detached;
            Db.Activities.Add(new Activity { EventId = L.EventId, UserId = Me.Id, Action = "deleted", Entity = "CatalogueList", EntityId = L.Id, Summary = $"Deleted the list \"{L.Name}\"" });
            await Db.SaveChangesAsync();
        }
        Flash("List deleted. The catalogue items stay in the catalogue.");
        return Redirect("/catalogue/lists");
    }
}
