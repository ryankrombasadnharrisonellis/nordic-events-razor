using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;

namespace NordicEvents.Web.Pages.Suppliers;

// Add, change or remove a supplier or a venue (Node: POST / PATCH / DELETE /suppliers and /venues in directory.js).
// Routes: /suppliers/new, /suppliers/{id}/edit, /venues/new, /venues/{id}/edit. Suppliers: admins, event managers
// and finance; venues: admins and event managers. Removing a supplier keeps its catering orders and budget lines
// (they lose the link); a venue that events use can't be removed.
public class EditModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Id { get; set; }
    public bool IsVenue => Request.Path.StartsWithSegments("/venues");
    public string Noun => IsVenue ? "venue" : "supplier";
    public string Base => IsVenue ? "/venues" : "/suppliers";
    public string ListUrl => IsVenue ? "/suppliers?tab=venues" : "/suppliers";
    public Field[] Fields => IsVenue ? SupplierDirectory.VenueFields : SupplierDirectory.SupplierFields;
    public object? Row { get; private set; }
    public string? RowName => (Row as Supplier)?.Name ?? (Row as Venue)?.Name;
    public int EventsUsing { get; private set; }
    public string FormId { get; private set; } = Ids.New();
    public Dictionary<string, string[]> Values { get; private set; } = [];
    public Dictionary<string, string> Errors { get; private set; } = [];

    private async Task<IActionResult?> LoadAsync()
    {
        if (!(IsVenue ? SupplierDirectory.CanEditVenues(Me) : SupplierDirectory.CanEditSuppliers(Me))) return StatusCode(StatusCodes.Status403Forbidden);
        if (string.IsNullOrEmpty(Id)) return null;
        Row = IsVenue ? await Db.Venues.FirstOrDefaultAsync(v => v.Id == Id) : await Db.Suppliers.FirstOrDefaultAsync(s => s.Id == Id);
        if (Row is null) return NotFound();
        if (IsVenue) EventsUsing = await Db.Events.CountAsync(e => e.VenueId == Id);
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        Values = SimpleForm.Values(Fields, Row);
        if (Row is null && !IsVenue) Values["category"] = [SupplierDirectory.Categories[0]];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? formId)
    {
        if (await LoadAsync() is { } stop) return stop;
        var (data, errors) = SimpleForm.Parse(Fields, Request.Form);
        // The Node app's wording for the required fields
        if (errors.ContainsKey("name")) errors["name"] = $"Give the {Noun} a name";
        if (IsVenue && errors.ContainsKey("city")) errors["city"] = "Which city is the venue in?";
        if (IsVenue && errors.ContainsKey("country")) errors["country"] = "Which country is the venue in?";
        if (!IsVenue && errors.ContainsKey("category")) errors["category"] = "Pick what kind of supplier it is";
        if (errors.Count > 0)
        {
            Errors = errors;
            Values = SimpleForm.Posted(Fields, Request.Form);
            if (formId is not null) FormId = formId;
            return Page();
        }

        if (Row is null)
        {
            // The form's id becomes the new row's id: sending the form twice adds it once
            var id = formId is not null && Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Ids.New();
            var exists = IsVenue ? await Db.Venues.AnyAsync(v => v.Id == id) : await Db.Suppliers.AnyAsync(s => s.Id == id);
            if (exists) return Redirect($"{Base}/{id}");
            object row = IsVenue ? new Venue { Id = id } : new Supplier { Id = id };
            RecordService.Apply(row, data);
            Db.Add(row);
            var summary = row is Venue v ? $"Added venue {v.Name}, {v.City}" : $"Added supplier {((Supplier)row).Name}";
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "created", Entity = IsVenue ? "Venue" : "Supplier", EntityId = id, Summary = summary });
            await Db.SaveChangesAsync();
            Flash($"{(IsVenue ? "Venue" : "Supplier")} added.");
            return Redirect($"{Base}/{id}");
        }

        var before = RecordService.Snapshot(Row);
        RecordService.Apply(Row, data);
        if (SimpleForm.Changed(Row, before))
        {
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "updated", Entity = IsVenue ? "Venue" : "Supplier", EntityId = Id, Summary = $"Updated {Noun} {RowName}" });
            await Db.SaveChangesAsync();
            Flash($"{(IsVenue ? "Venue" : "Supplier")} saved.");
        }
        else Flash("Nothing to change.");
        return Redirect($"{Base}/{Id}");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        if (Row is null) return NotFound();
        if (IsVenue && EventsUsing > 0)
        {
            TempData["Problem"] = $"{RowName} is used by {EventsUsing} event{(EventsUsing > 1 ? "s" : "")} - move {(EventsUsing > 1 ? "them" : "it")} to another venue first";
            return Redirect($"{Base}/{Id}");
        }
        var gone = IsVenue ? await Db.Venues.Where(v => v.Id == Id).ExecuteDeleteAsync() : await Db.Suppliers.Where(s => s.Id == Id).ExecuteDeleteAsync();
        if (gone > 0)
        {
            Db.Entry(Row).State = EntityState.Detached;
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "deleted", Entity = IsVenue ? "Venue" : "Supplier", EntityId = Id, Summary = $"Removed {Noun} {RowName}" });
            await Db.SaveChangesAsync();
            Flash($"{RowName} removed.");
        }
        return Redirect(ListUrl);
    }
}
