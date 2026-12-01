using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Events;

// Add / edit / remove one record inside an event (the Node app's side drawer with RecordForm).
// /events/{id}/records/{kind}          add
// /events/{id}/records/{kind}/{rowId}  edit or remove
// The kinds (fields, rules, wording) live in Records/Kinds.cs; saving in Records/RecordService.cs.
public class RecordModel(AppDb db, RecordService records) : AppPage(db)
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string KindKey { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? RowId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Back { get; set; } // where to go afterwards (a page in this app)

    public RecordKind Kind { get; private set; } = null!;
    public RecordCtx Ctx { get; private set; } = null!;
    public Event Event { get; private set; } = null!;
    public IReadOnlyList<Field> Fields { get; private set; } = [];
    public HashSet<string> EditableNames { get; private set; } = [];
    public Dictionary<string, string[]> Values { get; private set; } = [];
    public Dictionary<string, string> Errors { get; private set; } = [];
    public string? Problem { get; private set; }
    public string FormId { get; private set; } = Ids.New(); // a new record takes this id: sending the form twice adds it once
    public bool Creating => Ctx.Row is null;
    public bool CanDelete { get; private set; }

    public string ReturnUrl(string? rowId = null)
    {
        if (!string.IsNullOrEmpty(Back) && Back.StartsWith('/') && !Back.StartsWith("//") && !Back.StartsWith("/\\")) return Back;
        return $"/events/{Event.Id}?tab={Kind.Tab}{(rowId is null ? "" : $"#{Kind.Anchor}-{rowId}")}";
    }

    private async Task<IActionResult?> LoadAsync()
    {
        if (RecordService.Find(KindKey) is not { } kind) return NotFound();
        Kind = kind;
        // The event with what the forms pick from (people, hotels, sessions, delegates, stands, stock, offers, materials)
        var e = await Db.Events.AsNoTracking().AsSplitQuery().Include(x => x.Brands).ThenInclude(b => b.Brand)
            .Include(x => x.Staff).Include(x => x.Hotels).Include(x => x.Sessions).Include(x => x.Attendees).Include(x => x.Exhibitors)
            .Include(x => x.StockLines).Include(x => x.Offers).Include(x => x.Kit)
            .FirstOrDefaultAsync(x => x.Id == Id || x.Slug == Id);
        if (e is null) return NotFound();
        Event = e;
        Id = e.Id;
        var rights = await Access.ForEventAsync(Db, Me, e.Id);
        // The tab must be visible to them (budget also needs money)
        if (!rights.Sees(kind.Area) || (kind.Area == "budget" && !rights.Money)) return StatusCode(StatusCodes.Status403Forbidden);
        object? row = null;
        if (!string.IsNullOrEmpty(RowId))
        {
            row = await records.LoadAsync(kind, e.Id, RowId);
            if (row is null) return NotFound();
        }
        if (!RecordService.CanOpen(kind, Me, rights, row)) return StatusCode(StatusCodes.Status403Forbidden);
        Ctx = new RecordCtx
        {
            Event = e, Me = Me, Rights = rights, Lookups = await records.LookupsAsync(), Row = row, Rule = RecordService.RuleFor(kind, Me, rights),
            CanOverrideClash = kind.Guard is not null && await NordicEvents.Web.Services.MaterialBookings.CanOverrideAsync(Db, Me),
        };
        Fields = kind.Fields(Ctx).Where(f => !f.IsInput || RecordService.Shown(f, Ctx)).ToList();
        EditableNames = RecordService.Editable(kind, Ctx).Select(f => f.Name).ToHashSet();
        CanDelete = row is not null && RecordService.MayDelete(kind, Me, rights, row);
        return null;
    }

    private void FillFromRow()
    {
        var defaults = Ctx.Row is null ? Kind.Defaults?.Invoke(Ctx) ?? [] : [];
        foreach (var f in Fields.Where(f => f.IsInput))
        {
            object? v = Ctx.Row is null ? defaults.GetValueOrDefault(f.Name) : f.Local ? Kind.LocalValue?.Invoke(Ctx.Row, f.Name) : RecordService.Get(Ctx.Row, f);
            Values[f.Name] = RecordService.FormValue(f, v, Event);
        }
        // A link can start the form with some values filled in: ?d.phase=ON_SITE
        foreach (var (key, value) in Request.Query.Where(q => q.Key.StartsWith("d.")))
            if (Fields.Any(f => f.Name == key[2..] && EditableNames.Contains(f.Name))) Values[key[2..]] = value.Select(x => x ?? "").ToArray();
    }

    public async Task<IActionResult> OnGetAsync()
    {
        // A picker on a tab chose the row: /records/{kind}?row={id} → /records/{kind}/{id}
        if (string.IsNullOrEmpty(RowId) && Request.Query["row"].FirstOrDefault() is { Length: > 0 } row)
            return Redirect($"/events/{Uri.EscapeDataString(Id)}/records/{Uri.EscapeDataString(KindKey)}/{Uri.EscapeDataString(row)}" +
                QueryString.Create(Request.Query.Where(q => q.Key != "row")).ToUriComponent());
        if (await LoadAsync() is { } stop) return stop;
        FillFromRow();
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(string? formId)
    {
        if (await LoadAsync() is { } stop) return stop;
        var (body, errors) = records.Parse(Kind, Ctx, name => Request.Form[name].Select(x => x ?? "").ToArray(), Creating);
        if (errors.Count == 0)
        {
            try
            {
                var saved = Creating ? await records.CreateAsync(Kind, Ctx, body, formId) : await records.UpdateAsync(Kind, Ctx, Ctx.Row!, body);
                Flash(saved.Message ?? (Creating ? $"{Cap(Kind.Noun)} added." : saved.Changed ? "Saved." : "Nothing to change."));
                return Redirect(ReturnUrl(saved.Id));
            }
            catch (UserError ex) { Problem = ex.Message; }
            catch (NotAllowed) { return StatusCode(StatusCodes.Status403Forbidden); }
        }
        // Show the form again with what they typed
        Errors = errors;
        FillFromRow();
        foreach (var name in EditableNames) Values[name] = Request.Form[name].Select(x => x ?? "").ToArray();
        if (formId is not null) FormId = formId;
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await LoadAsync() is { } stop) return stop;
        if (Ctx.Row is null || !CanDelete) return StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var removed = await records.DeleteAsync(Kind, Ctx, Ctx.Row);
            Flash(removed ? $"{Cap(Kind.Noun)} removed." : $"That {Kind.Noun} was already removed.");
        }
        catch (NotAllowed) { return StatusCode(StatusCodes.Status403Forbidden); }
        catch (UserError ex) { TempData["Problem"] = ex.Message; }
        return Redirect(ReturnUrl());
    }

    private static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];
}
