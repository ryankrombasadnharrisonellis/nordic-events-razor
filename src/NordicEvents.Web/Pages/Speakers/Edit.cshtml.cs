using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Speakers;

// Add, change or remove one speaker in the directory (Node: /speakers routes in api.js). A speaker who is on an event
// stays until they're taken off that event - removing them would also take them out of its plan.
// A photo straight from a phone or camera (often 3-10 MB) must reach the page, so a too-big photo gets a message on the
// form instead of a bare 400 error page. The browser normally shrinks it first (site.js, input[data-photo]).
[RequestFormLimits(MultipartBodyLengthLimit = 25 * 1024 * 1024)]
[RequestSizeLimit(26 * 1024 * 1024)]
public class EditModel(AppDb db) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string? Id { get; set; }
    public Speaker? Speaker { get; private set; }
    public List<string> OnEvents { get; private set; } = [];
    public string FormId { get; private set; } = Ids.New();
    public Dictionary<string, string[]> Values { get; private set; } = [];
    public Dictionary<string, string> Errors { get; private set; } = [];
    public string? Problem { get; private set; }

    private static readonly Field[] DirectoryFields =
    [
        new() { Name = "name", Label = "Name", Required = true, Wide = true },
        new() { Name = "title", Label = "Job title", Placeholder = "e.g. Functional medicine doctor" },
        new() { Name = "organisation", Label = "Organisation" },
        new() { Name = "country", Label = "Based in (country)", Suggestions = EventOptions.Countries.Keys.Order().ToArray() },
        new() { Name = "email", Label = "Email" },
        new() { Name = "phone", Label = "Phone" },
        new() { Name = "topics", Label = "Topics", Wide = true, Placeholder = "e.g. Gut health, hormones, nutrigenomics" },
        new() { Name = "bio", Label = "Short bio", Type = FieldType.Textarea, Wide = true },
        new() { Name = "linkedin", Label = "LinkedIn or website", Wide = true },
        new() { Name = "photoUrl", Label = "Photo link", Wide = true, Placeholder = "https://…" },
        new() { Name = "isInternal", Label = "Nordic speaker", Type = FieldType.Bool, CheckLabel = "Works for Nordic Group" },
    ];
    private static readonly Field[] FeeFields =
    [
        new() { Name = "defaultFee", Label = "Default speaker fee", Type = FieldType.Money, Hint = "Leave blank if unknown. Enter 0 for no fee." },
        new() { Name = "feeCurrency", Label = "Fee currency", Type = FieldType.Ref,
                Options = EventOptions.Currencies.Select(code => new Opt(code, code)).ToArray() },
    ];
    public IReadOnlyList<Field> Fields => Access.CanManageSpeakerFees(Me.Role) ? [.. DirectoryFields, .. FeeFields] : DirectoryFields;
    public HashSet<string> Names => Fields.Select(f => f.Name).ToHashSet();

    private async Task<IActionResult?> LoadAsync()
    {
        if (!Access.CanEdit(Me.Role)) return StatusCode(StatusCodes.Status403Forbidden);
        if (string.IsNullOrEmpty(Id)) return null;
        Speaker = await Db.Speakers.FirstOrDefaultAsync(s => s.Id == Id);
        if (Speaker is null) return NotFound();
        OnEvents = await (from p in Db.EventStaff join e in Db.Events on p.EventId equals e.Id where p.SpeakerId == Speaker.Id select e.Name).ToListAsync();
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        foreach (var f in Fields)
            Values[f.Name] = Speaker is null || f.Name == "photoUrl" && ProfilePhoto.WebLink(Speaker.PhotoUrl) is null
                ? [] : RecordService.FormValue(f, RecordService.Get(Speaker, f), new Event());
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? formId, IFormFile? photo, bool removePhoto)
    {
        if (await LoadAsync() is { } stop) return stop;
        var data = new Dictionary<string, object?>();
        foreach (var f in Fields)
        {
            try
            {
                var v = RecordService.ParseValue(f, Request.Form[f.Name].Select(x => x ?? "").ToArray(), new Event());
                if (v is string str) v = str[..Math.Min(str.Length, f.Name switch { "bio" => 4000, "photoUrl" => 1000, "country" => 100, _ => 300 })];
                data[f.Name] = v;
            }
            catch (UserError ex) { Errors[f.Name] = ex.Message; }
        }
        if (data.GetValueOrDefault("defaultFee") is decimal fee)
        {
            if (fee > 99_999_999.99m || decimal.Round(fee, 2) != fee)
                Errors["defaultFee"] = "Use an amount up to 99,999,999.99 with at most two decimal places";
            if (data.GetValueOrDefault("feeCurrency") is not string currency || !EventOptions.Currencies.Contains(currency))
                Errors["feeCurrency"] = "Pick a currency for the fee";
        }
        else if (data.ContainsKey("feeCurrency")) data["feeCurrency"] = null;
        if (data["name"] is null) Errors["name"] = "Give the speaker a name";
        if (data["email"] is string mail && !Regex.IsMatch(mail, @"^[^\s@]+@[^\s@]+\.[^\s@]+$")) Errors["email"] = "That email address doesn't look right";
        if (data["photoUrl"] is string link && ProfilePhoto.WebLink(link) is null) Errors["photoUrl"] = "Enter a valid website address";
        try
        {
            var uploaded = await ProfilePhoto.UploadAsync(photo, HttpContext.RequestAborted);
            data["photoUrl"] = uploaded ?? (removePhoto ? null : data["photoUrl"] ?? Speaker?.PhotoUrl);
        }
        catch (UserError ex) { Errors["photo"] = ex.Message; }
        if (Errors.Count > 0)
        {
            foreach (var f in Fields) Values[f.Name] = Request.Form[f.Name].Select(x => x ?? "").ToArray();
            if (formId is not null) FormId = formId;
            return Page();
        }
        if (Speaker is null)
        {
            // The form's id becomes the speaker's id: sending the form twice adds one speaker
            var id = formId is not null && Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Ids.New();
            if (await Db.Speakers.AnyAsync(s => s.Id == id)) return Redirect($"/speakers/{id}/profile");
            var s = new Speaker { Id = id };
            RecordService.Apply(s, data);
            Db.Speakers.Add(s);
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "created", Entity = "Speaker", EntityId = id, Summary = $"Added speaker {s.Name}" });
            await Db.SaveChangesAsync();
            Flash("Speaker added. Add them to an event on its Agenda & speakers tab.");
            return Redirect($"/speakers/{id}/profile");
        }
        var before = RecordService.Snapshot(Speaker);
        RecordService.Apply(Speaker, data);
        if (RecordService.Snapshot(Speaker).Any(kv => !Equals(kv.Value, before.GetValueOrDefault(kv.Key))))
        {
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "updated", Entity = "Speaker", EntityId = Speaker.Id, Summary = $"Updated speaker {Speaker.Name}" });
            await Db.SaveChangesAsync();
            Flash("Speaker saved.");
        }
        else Flash("Nothing to change.");
        return Redirect($"/speakers/{Speaker.Id}/profile");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        if (Speaker is null) return NotFound();
        if (OnEvents.Count > 0)
        {
            TempData["Problem"] = $"{Speaker.Name} is on {string.Join(", ", OnEvents)}. Take them off {(OnEvents.Count > 1 ? "those events" : "that event")} first.";
            return Redirect($"/speakers/{Speaker.Id}");
        }
        if (await Db.Speakers.Where(s => s.Id == Speaker.Id).ExecuteDeleteAsync() > 0)
        {
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = "deleted", Entity = "Speaker", EntityId = Speaker.Id, Summary = $"Removed speaker {Speaker.Name}" });
            Db.Entry(Speaker).State = EntityState.Detached;
            await Db.SaveChangesAsync();
            Flash($"{Speaker.Name} removed from the directory.");
        }
        return Redirect("/speakers");
    }
}
