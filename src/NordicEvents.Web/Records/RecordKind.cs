using System.Globalization;
using NordicEvents.Web.Data;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Records;

// Everything that lives inside an event (tasks, delegates, cost lines, people, hotels...) is described once here:
// its fields, who may change it and the checks before saving. The Node app's server/routes/records.js (rules) and
// client/src/lib/recordForms.js (form) in one place. RecordService saves; Pages/Events/Record shows the form.

public enum FieldType { Text, Textarea, Int, Float, Money, Date, DateTime, Bool, Enum, Ref, Currency, Pct, DayMap, Multi, Heading }

public sealed record Opt(string Value, string Label, string? Group = null, bool Disabled = false);

// Show a field only while another field has one of these values (or, with Not, none of them).
// Checked in the browser as you type and again on the server: a field that isn't shown is saved empty.
public sealed record ShowIf(string Field, string[] Values, bool Not = false)
{
    public bool Test(string? value) => Values.Contains(value ?? "") != Not;
}

public sealed class Field
{
    public required string Name { get; init; } // camelCase, as the Node API (the entity property is the PascalCase form)
    public required string Label { get; init; }
    public FieldType Type { get; init; } = FieldType.Text;
    public bool Required { get; init; }
    public bool CreateOnly { get; init; }
    public bool EditOnly { get; init; }
    public bool Wide { get; init; }
    public bool Local { get; init; } // not a column: read by the kind's own steps (e.g. task owners)
    public bool IsMoney { get; init; } // left out for people who may not see money on this event
    public int Min { get; init; }
    public string? Step { get; init; }
    public string? Hint { get; init; }
    public string? Placeholder { get; init; } // select: the empty choice ("Not decided"); text: the grey example
    public bool NoEmpty { get; init; } // select without an empty choice
    public Type? EnumType { get; init; }
    public IReadOnlyList<Opt>? Options { get; init; }
    public IReadOnlyList<string>? Suggestions { get; init; } // typed freely, with these offered
    public IReadOnlyList<string>? DayKeys { get; init; } // DayMap: the days (yyyy-MM-dd)
    public string DayDefault { get; init; } = "YES"; // DayMap: a day not in the saved map
    public ShowIf? Show { get; init; }
    public bool Disabled { get; init; } // shown, not editable here
    public string? DisabledHint { get; init; }
    public bool EventZone { get; init; } // DateTime typed in the event's own time zone (else UTC)
    public string? CheckLabel { get; init; }
    public string? Empty { get; init; } // shown instead of an empty list of choices

    public string Property => char.ToUpperInvariant(Name[0]) + Name[1..];
    public bool IsInput => Type != FieldType.Heading;

    public IEnumerable<Opt> Choices() =>
        Options ?? (EnumType is null ? [] : Enum.GetValues(EnumType).Cast<Enum>().Select(v => new Opt(Lib.Fmt.Code(v), Lib.Fmt.Label(v))));

    // ── Shorthands ──
    public static Field H(string text, string? intro = null) => new() { Name = "_h_" + text, Label = text, Type = FieldType.Heading, Local = true, Hint = intro };
    public static Field Of<TEnum>(string name, string label, bool required = false) where TEnum : struct, Enum =>
        new() { Name = name, Label = label, Type = FieldType.Enum, EnumType = typeof(TEnum), Required = required, NoEmpty = !required };
    public static readonly Opt[] YesNoTbc = [new("YES", "Yes"), new("NO", "No"), new("TBC", "TBC")];
}

// What a role may do with a kind of record (records.js PERMS): everything, rows that are theirs, add only, or only some fields
public sealed record Perm(bool All = false, Func<object, CurrentUser, bool>? Own = null, Func<IReadOnlyDictionary<string, object?>, CurrentUser, bool>? Create = null, string[]? Fields = null)
{
    public static readonly Perm Everything = new(All: true);
}

public enum Rule { None, All, Own, Fields }

public sealed class RecordCtx
{
    public required Event Event { get; init; }
    public required CurrentUser Me { get; init; }
    public required EventRights Rights { get; init; }
    public required Lookups Lookups { get; init; }
    public object? Row { get; init; } // the record being edited (null when adding)
    public Rule Rule { get; init; }
    public bool CanOverrideClash { get; init; } // the one login allowed to approve a material clash
    public string Currency => Event.Currency;
}

// The steps a kind runs while saving (inside the transaction)
public sealed class SaveCtx
{
    public required AppDb Db { get; init; }
    public required Event Event { get; init; }
    public required CurrentUser Me { get; init; }
    public required Dictionary<string, object?> Data { get; init; } // parsed, about to be saved (may be changed)
    public required IReadOnlyDictionary<string, object?> Body { get; init; } // everything sent, incl. local fields
    public IReadOnlyDictionary<string, object?>? Existing { get; init; } // the row before (null when adding)
    public bool Creating => Existing is null;
    public object? Row { get; set; } // after saving
    public object? Merged(string name) => Data.TryGetValue(name, out var v) ? v : Existing?.GetValueOrDefault(name);
    public bool Sent(string name) => Body.ContainsKey(name);
    public List<string> ExtraLog { get; } = []; // more activity lines (e.g. owners changed)
}

public sealed class RecordKind
{
    public required string Key { get; init; } // in the address: /events/{id}/records/{key}
    public required string Path { get; init; } // the record type (records.js path): decides area and role rules
    public required string Noun { get; init; }
    public required Type Entity { get; init; }
    public required string EntityName { get; init; } // Activity.entity, e.g. "BudgetLine"
    public required string Tab { get; init; } // the event tab it lives on
    public required Func<RecordCtx, IReadOnlyList<Field>> Fields { get; init; }
    public Dictionary<Role, Perm> Perms { get; init; } = [];
    public Perm? OwnRule { get; init; } // what "view" on a custom grant still allows (own tasks, own row)
    public Func<SaveCtx, Task>? Prepare { get; init; }
    public Func<SaveCtx, Task<bool>>? AfterSave { get; init; } // true when it changed something
    public Func<SaveCtx, Task>? BeforeDelete { get; init; }
    public Func<AppDb, object, Task>? Load { get; init; } // load what the rules need (e.g. task owners)
    public Func<object, string, object?>? LocalValue { get; init; } // the value of a non-column field on a row (task owners, session speakers)
    public Func<SaveCtx, Func<Task>, Task>? Guard { get; init; } // wraps the save (e.g. the stock check for catalogue materials)
    public required Func<object, AppDb, Task<string>> Describe { get; init; }
    public Func<string, string, IReadOnlyDictionary<string, object?>, IReadOnlyDictionary<string, object?>?, string>? Summary { get; init; }
    public Func<RecordCtx, Dictionary<string, object?>>? Defaults { get; init; }
    public Func<RecordCtx, Dictionary<string, object?>>? Fixed { get; init; } // always sent with the form (e.g. a walk-in)
    public string? Duplicate { get; init; }
    public IReadOnlyDictionary<string, object?> CreateMarks { get; init; } = new Dictionary<string, object?>(); // always sent when adding (decides who may add)

    // The form
    public required string Title { get; init; }
    public Func<object, string>? EditTitle { get; init; }
    public Func<RecordCtx, string?>? Subtitle { get; init; }
    public string SubmitLabel { get; init; } = "Save";
    public string? DeleteLabel { get; init; }
    public string? DeleteQuestion { get; init; }
    public bool NoDelete { get; init; }
    public string? Note { get; init; }
    public string Anchor { get; init; } = "r"; // row anchor on the tab: #{Anchor}-{id}

    public string Area => Access.AreaOf(Path);
    public string Things => Noun == "person" ? "people" : Noun + "s";
}

public sealed class Lookups
{
    public List<User> Users { get; init; } = [];
    public List<Supplier> Suppliers { get; init; } = [];
    public List<(string Id, string Name, DateTime Start)> Events { get; init; } = [];
    public List<Speaker> Speakers { get; init; } = [];
    public List<Product> Products { get; init; } = [];
}

public sealed class UserError(string message) : Exception(message);
public sealed class NotAllowed(string message) : Exception(message);

public static class Values
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    // Date-only fields are saved at midday UTC, so the calendar day reads the same everywhere
    public static DateTime Midday(DateTime day) => DateTime.SpecifyKind(day.Date.AddHours(12), DateTimeKind.Utc);
}

// What the shared field grid (Pages/Shared/_FieldGrid.cshtml) draws: the fields, which can be changed, their values and errors
public sealed record FieldGrid(IReadOnlyList<Field> Fields, IReadOnlySet<string> EditableNames, IReadOnlyDictionary<string, string[]> Values, IReadOnlyDictionary<string, string> Errors);
