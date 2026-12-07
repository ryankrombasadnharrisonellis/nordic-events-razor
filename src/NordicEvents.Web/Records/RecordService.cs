using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Records;

// Add / edit / remove any record inside an event, with the same rules as the Node app's records.js:
// fields parsed by type, required fields, role and per-event access checks, the kind's own checks, one Activity row.
// Sending the same form twice is harmless: a new record takes the id the form was given (a second insert finds it
// already there), an edit that changes nothing logs nothing, and a second delete finds nothing to delete.
public class RecordService(AppDb db)
{
    private static readonly NullabilityInfoContext Nullability = new();

    public static RecordKind? Find(string key) => Kinds.All.GetValueOrDefault(key);

    // ── Who may do what (records.js checkPerms; client lib/plan.js rule) ──
    public static Rule RuleFor(RecordKind kind, CurrentUser me, EventRights rights)
    {
        if (rights.Full || rights.FromTasks.Contains(kind.Area)) return Rule.All;
        if (rights.Custom)
        {
            if (rights.Edits(kind.Area)) return Rule.All;
            return rights.Sees(kind.Area) && kind.OwnRule is not null ? Rule.Own : Rule.None;
        }
        if (me.Role == Role.Viewer || !kind.Perms.TryGetValue(me.Role, out var p)) return Rule.None;
        return p.All ? Rule.All : p.Fields is not null ? Rule.Fields : Rule.Own;
    }

    // May this person open the form for this row (or add one, when row is null)?
    public static bool CanOpen(RecordKind kind, CurrentUser me, EventRights rights, object? row)
    {
        var perm = PermFor(kind, me, rights);
        if (perm is null) return false;
        if (perm.All) return true;
        if (row is null) return perm.Create?.Invoke(kind.CreateMarks, me) ?? false;
        return perm.Fields is not null || (perm.Own?.Invoke(row, me) ?? false);
    }

    public static bool MayDelete(RecordKind kind, CurrentUser me, EventRights rights, object row)
    {
        if (kind.NoDelete) return false;
        try { CheckPerms(kind, me, rights, row, new Dictionary<string, object?>(), creating: false, deleting: true); return true; }
        catch (NotAllowed) { return false; }
    }

    private static Perm? PermFor(RecordKind kind, CurrentUser me, EventRights rights)
    {
        if (rights.Full || rights.FromTasks.Contains(kind.Area)) return Perm.Everything;
        if (rights.Custom)
        {
            if (rights.Edits(kind.Area)) return Perm.Everything;
            return rights.Sees(kind.Area) ? kind.OwnRule : null;
        }
        if (me.Role == Role.Viewer) return null;
        return kind.Perms.GetValueOrDefault(me.Role);
    }

    private static void CheckPerms(RecordKind kind, CurrentUser me, EventRights rights, object? existing, IReadOnlyDictionary<string, object?> body, bool creating, bool deleting)
    {
        if (rights.Full || rights.FromTasks.Contains(kind.Area)) return;
        // Someone who owns a task can't hand it to somebody else - the event's admin delegates
        var passingOn = kind.Path == "tasks" && !creating && body.TryGetValue("ownerIds", out var o) && o is List<string> ids
            && !ids.ToHashSet().SetEquals(((EventTask)existing!).Owners.Select(x => x.UserId));
        string Verb() => creating ? "add" : deleting ? "remove" : "change";
        if (rights.Custom)
        {
            var level = rights.Areas.GetValueOrDefault(kind.Area, Level.View);
            if (level == Level.Edit) return;
            var own = kind.OwnRule;
            var ok = level == Level.View && own is not null && !deleting && !passingOn
                && (creating ? own.Create?.Invoke(body, me) ?? false : own.Own?.Invoke(existing!, me) ?? false);
            if (ok) return;
            throw new NotAllowed(level == Level.Hidden ? $"{Access.AreaLabel(kind.Area)} is hidden for you on this event"
                : $"You can see {kind.Things} on this event but not {Verb()} them - ask the event's admin");
        }
        var no = new NotAllowed($"Your role can't {Verb()} {kind.Things} here - ask an event manager");
        if (me.Role == Role.Viewer || !kind.Perms.TryGetValue(me.Role, out var rule)) throw no;
        if (passingOn && !rule.All && rule.Own is not null) throw no;
        if (rule.All) return;
        if (creating) { if (rule.Create?.Invoke(body, me) ?? false) return; throw no; }
        if (rule.Own is null && rule.Fields is null) throw no;
        if (rule.Own is not null && !rule.Own(existing!, me)) throw no;
        if (rule.Fields is not null && (deleting || body.Keys.Any(k => !rule.Fields.Contains(k)))) throw no;
    }

    // ── Lookups for the dropdowns ──
    public async Task<Lookups> LookupsAsync() => new()
    {
        Users = await db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.Name).ToListAsync(),
        Suppliers = await db.Suppliers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(),
        Events = (await db.Events.AsNoTracking().OrderByDescending(e => e.StartDate).Select(e => new { e.Id, e.Name, e.StartDate }).ToListAsync())
            .Select(e => (e.Id, e.Name, e.StartDate)).ToList(),
        Speakers = await db.Speakers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(),
        Products = await db.Products.AsNoTracking().Where(p => p.Active).OrderBy(p => p.Name).ToListAsync(),
    };

    public async Task<object?> LoadAsync(RecordKind kind, string eventId, string id)
    {
        var row = await db.FindAsync(kind.Entity, id);
        if (row is null || (string?)kind.Entity.GetProperty("EventId")!.GetValue(row) != eventId) return null;
        if (kind.Load is not null) await kind.Load(db, row);
        return row;
    }

    // The fields this person can fill in on this form: create-only / edit-only, money, field-limited roles, disabled ones
    public static List<Field> Editable(RecordKind kind, RecordCtx ctx) =>
        kind.Fields(ctx).Where(f => f.IsInput && !f.Disabled && Shown(f, ctx)).Where(f =>
        {
            if (ctx.Rule == Rule.Fields && PermFor(kind, ctx.Me, ctx.Rights)?.Fields is { } only && !only.Contains(f.Name)) return false;
            return true;
        }).ToList();

    // On the form at all (create-only fields go once the record exists; money only for those who may see it)
    public static bool Shown(Field f, RecordCtx ctx) =>
        !(ctx.Row is not null && f.CreateOnly) && !(ctx.Row is null && f.EditOnly) && !(f.IsMoney && !ctx.Rights.Money);

    // ── Reading the form ──
    // form: the posted values (one or more per name). present: the names the form offered for editing.
    public (Dictionary<string, object?> Body, Dictionary<string, string> Errors) Parse(RecordKind kind, RecordCtx ctx, Func<string, string[]> form, bool creating)
    {
        var editable = Editable(kind, ctx);
        var all = kind.Fields(ctx);
        var errors = new Dictionary<string, string>();
        var body = new Dictionary<string, object?>();
        // A field whose ShowIf is false is sent empty (hidden on the form); the field it depends on may not be on the form
        string? Raw(string name)
        {
            if (editable.Any(f => f.Name == name)) return form(name).FirstOrDefault();
            return ctx.Row is null ? null : FormValue(all.First(f => f.Name == name), Get(ctx.Row, all.First(f => f.Name == name)), ctx.Event).FirstOrDefault();
        }
        foreach (var f in editable)
        {
            try
            {
                var shown = f.Show is null || f.Show.Test(Raw(f.Show.Field));
                var v = shown ? ParseValue(f, form(f.Name), ctx.Event) : (f.Type == FieldType.Bool ? false : f.Type == FieldType.Multi ? new List<string>() : null);
                if (f.Required && shown && v is null) throw new UserError($"{f.Label} is needed");
                body[f.Name] = v;
            }
            catch (UserError e) { errors[f.Name] = e.Message; }
        }
        if (creating)
            foreach (var f in all.Where(f => f.Required && f.IsInput && !f.Disabled && !body.ContainsKey(f.Name) && !errors.ContainsKey(f.Name) && Shown(f, ctx)))
                if (!(kind.Fixed?.Invoke(ctx).ContainsKey(f.Name) ?? false)) errors[f.Name] = $"{f.Label} is needed";
        foreach (var (k, v) in kind.Fixed?.Invoke(ctx) ?? []) body[k] = v;
        return (body, errors);
    }

    public static object? ParseValue(Field f, string[] raw, Event e)
    {
        var v = raw.FirstOrDefault()?.Trim();
        if (f.Type == FieldType.Bool) return raw.Any(x => x is "true" or "on");
        if (f.Type == FieldType.Multi) return raw.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (f.Type == FieldType.DayMap)
        {
            // Sent as "2027-01-15=YES" pairs
            var map = new Dictionary<string, string>();
            foreach (var pair in raw)
            {
                var parts = pair.Split('=', 2);
                if (parts.Length != 2 || !Regex.IsMatch(parts[0], @"^\d{4}-\d{2}-\d{2}$") || parts[1] is not ("YES" or "NO" or "TBC")) throw new UserError($"{f.Label} is not valid");
                map[parts[0]] = parts[1];
            }
            return map.Count == 0 ? null : JsonSerializer.Serialize(map);
        }
        if (string.IsNullOrEmpty(v)) return null;
        switch (f.Type)
        {
            case FieldType.Text or FieldType.Textarea: return v;
            case FieldType.Ref: return v;
            case FieldType.Currency:
                if (!Regex.IsMatch(v, "^[A-Z]{3}$")) throw new UserError("Pick a currency");
                return v;
            case FieldType.Enum:
            {
                var opt = f.Choices().FirstOrDefault(o => o.Value == v) ?? throw new UserError($"Pick a valid {f.Label.ToLowerInvariant()}");
                return f.EnumType is null ? opt.Value : Enum.GetValues(f.EnumType).Cast<Enum>().First(x => Fmt.Code(x) == opt.Value);
            }
            case FieldType.Date:
                return DateTime.TryParseExact(v[..Math.Min(10, v.Length)], "yyyy-MM-dd", Values.Inv, DateTimeStyles.None, out var d)
                    ? Values.Midday(d) : throw new UserError($"{f.Label} is not a valid date");
            case FieldType.DateTime:
                if (!DateTime.TryParseExact(v, ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], Values.Inv, DateTimeStyles.None, out var local)) throw new UserError($"{f.Label} is not a valid date and time");
                return f.EventZone ? Tz.ToUtc(local, e.Timezone) : DateTime.SpecifyKind(local, DateTimeKind.Utc);
            case FieldType.Int:
                if (!int.TryParse(v, NumberStyles.Integer, Values.Inv, out var n) || n < f.Min)
                    throw new UserError($"{f.Label} must be a whole number of {f.Min} or more");
                return n;
            case FieldType.Float or FieldType.Money:
                if (!decimal.TryParse(v, NumberStyles.Number, Values.Inv, out var m) || m < 0)
                    throw new UserError($"{f.Label} must be {(f.Type == FieldType.Money ? "an amount" : "a number")} of 0 or more");
                return m;
            case FieldType.Pct:
                if (!decimal.TryParse(v, NumberStyles.Number, Values.Inv, out var p) || p < 0 || p > 100) throw new UserError($"{f.Label} must be between 0% and 100%");
                return Math.Round(p / 100m, 4);
            default: return v;
        }
    }

    // ── Values on a row (by field name) ──
    private static PropertyInfo? Prop(Type t, Field f) => f.Local ? null : t.GetProperty(f.Property);

    public static object? Get(object row, Field f) => Prop(row.GetType(), f)?.GetValue(row);

    public static Dictionary<string, object?> Snapshot(object row) =>
        row.GetType().GetProperties().Where(p => IsColumn(p.PropertyType))
            .ToDictionary(p => char.ToLowerInvariant(p.Name[0]) + p.Name[1..], p => p.PropertyType == typeof(List<string>) ? new List<string>((List<string>)p.GetValue(row)!) : p.GetValue(row));

    private static bool IsColumn(Type t)
    {
        var u = Nullable.GetUnderlyingType(t) ?? t;
        return u.IsPrimitive || u.IsEnum || u == typeof(string) || u == typeof(decimal) || u == typeof(DateTime) || t == typeof(List<string>);
    }

    // Columns that can't be empty in the database: an empty value means "keep the default / leave as it is"
    private static bool NotNull(PropertyInfo p) =>
        p.PropertyType.IsValueType ? Nullable.GetUnderlyingType(p.PropertyType) is null : Nullability.Create(p).WriteState == NullabilityState.NotNull;

    // A date-only field whose calendar day didn't change keeps the time it was stored with (older rows sit at
    // midnight, new ones at midday): an unchanged date is never counted as a change
    public static void KeepSameDays(IEnumerable<Field> fields, object row, Dictionary<string, object?> data)
    {
        foreach (var f in fields.Where(f => f.Type == FieldType.Date && data.ContainsKey(f.Name)))
            if (data[f.Name] is DateTime d && Get(row, f) is DateTime was && was.Date == d.Date) data[f.Name] = was;
    }

    public static void Apply(object row, Dictionary<string, object?> data)
    {
        foreach (var (k, v) in data)
        {
            var p = row.GetType().GetProperty(char.ToUpperInvariant(k[0]) + k[1..]);
            if (p is null || !IsColumn(p.PropertyType)) continue;
            if (v is null && NotNull(p)) continue;
            var target = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            object? value = v switch
            {
                null => null,
                decimal d when target == typeof(double) => (double)d,
                decimal d when target == typeof(int) => (int)d,
                _ => v,
            };
            p.SetValue(row, value);
        }
    }

    // How a value shows in the form (strings, as an <input> takes them)
    public static string[] FormValue(Field f, object? v, Event e) => v switch
    {
        null => [],
        bool b => [b ? "true" : ""],
        Enum x => [Fmt.Code(x)],
        List<string> l => l.ToArray(),
        DateTime d when f.Type == FieldType.Date => [d.ToString("yyyy-MM-dd", Values.Inv)],
        DateTime d when f.Type == FieldType.DateTime => [(f.EventZone ? Tz.Local(d, e.Timezone) : d).ToString("yyyy-MM-ddTHH:mm", Values.Inv)],
        decimal m when f.Type == FieldType.Pct => [(m * 100m).ToString("0.##", Values.Inv)],
        decimal m => [m.ToString("0.##", Values.Inv)],
        double d => [d.ToString("0.##", Values.Inv)],
        string s when f.Type == FieldType.DayMap => DayPairs(s),
        IFormattable x => [x.ToString(null, Values.Inv)],
        _ => [v.ToString() ?? ""],
    };

    private static string[] DayPairs(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json)?.Select(kv => $"{kv.Key}={kv.Value}").ToArray() ?? []; }
        catch (JsonException) { return []; }
    }

    // ── Saving ──
    public sealed record Saved(string Id, bool Changed, string? Message = null);

    public async Task<Saved> CreateAsync(RecordKind kind, RecordCtx ctx, Dictionary<string, object?> body, string? formId)
    {
        CheckPerms(kind, ctx.Me, ctx.Rights, null, body, creating: true, deleting: false);
        var id = formId is not null && Regex.IsMatch(formId, "^c[0-9a-z]{24}$") ? formId : Ids.New();
        var data = body.Where(kv => kind.Fields(ctx).Any(f => f.Name == kv.Key && !f.Local) || !kind.Fields(ctx).Any(f => f.Name == kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var save = new SaveCtx { Db = db, Event = ctx.Event, Me = ctx.Me, Data = data, Body = body };
            if (kind.Prepare is not null) await kind.Prepare(save);
            var row = Activator.CreateInstance(kind.Entity)!;
            kind.Entity.GetProperty("Id")!.SetValue(row, id);
            kind.Entity.GetProperty("EventId")!.SetValue(row, ctx.Event.Id);
            Apply(row, data);
            save.Row = row;
            async Task Work()
            {
                db.Add(row);
                await db.SaveChangesAsync();
                if (kind.AfterSave is not null) await kind.AfterSave(save);
            }
            if (kind.Guard is not null) await kind.Guard(save, Work); else await Work();
            var what = await kind.Describe(row, db);
            Log(ctx, "created", kind, id, Summary(kind, "Added", what, Snapshot(row), null));
            foreach (var line in save.ExtraLog) Log(ctx, "updated", kind, id, line);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return new(id, true);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } pg)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            // The same form sent twice: the record is already there
            if (pg.ConstraintName?.EndsWith("_pkey") == true && await db.FindAsync(kind.Entity, id) is not null) return new(id, false, $"That {kind.Noun} was already added.");
            throw new UserError(kind.Duplicate ?? $"That {kind.Noun} already exists");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23503" })
        {
            throw new UserError("Something it points to no longer exists - refresh and try again");
        }
    }

    public async Task<Saved> UpdateAsync(RecordKind kind, RecordCtx ctx, object row, Dictionary<string, object?> body)
    {
        CheckPerms(kind, ctx.Me, ctx.Rights, row, body, creating: false, deleting: false);
        var id = (string)kind.Entity.GetProperty("Id")!.GetValue(row)!;
        var fields = kind.Fields(ctx);
        var data = body.Where(kv => fields.Any(f => f.Name == kv.Key && !f.Local && !f.CreateOnly) || !fields.Any(f => f.Name == kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        var before = Snapshot(row);
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var save = new SaveCtx { Db = db, Event = ctx.Event, Me = ctx.Me, Data = data, Body = body, Existing = before, Row = row };
            if (kind.Prepare is not null) await kind.Prepare(save);
            KeepSameDays(fields, row, data);
            Apply(row, data);
            var after = Snapshot(row);
            var fieldsChanged = after.Any(kv => kv.Key != "updatedAt" && !Same(kv.Value, before.GetValueOrDefault(kv.Key)));
            var othersChanged = false;
            async Task Work()
            {
                if (fieldsChanged) await db.SaveChangesAsync();
                othersChanged = kind.AfterSave is not null && await kind.AfterSave(save);
            }
            if (kind.Guard is not null && fieldsChanged) await kind.Guard(save, Work); else await Work();
            // Only a real change is logged: the same form sent twice adds nothing to the activity feed
            if (fieldsChanged) Log(ctx, "updated", kind, id, Summary(kind, "Updated", await kind.Describe(row, db), after, before));
            foreach (var line in save.ExtraLog) Log(ctx, "updated", kind, id, line);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return new(id, fieldsChanged || othersChanged);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new UserError(kind.Duplicate ?? $"That {kind.Noun} already exists");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23503" })
        {
            throw new UserError("Something it points to no longer exists - refresh and try again");
        }
    }

    private static bool Same(object? a, object? b) =>
        a is List<string> la && b is List<string> lb ? la.SequenceEqual(lb) : Equals(a, b);

    public async Task<bool> DeleteAsync(RecordKind kind, RecordCtx ctx, object row)
    {
        CheckPerms(kind, ctx.Me, ctx.Rights, row, new Dictionary<string, object?>(), creating: false, deleting: true);
        var id = (string)kind.Entity.GetProperty("Id")!.GetValue(row)!;
        await using var tx = await db.Database.BeginTransactionAsync();
        var what = await kind.Describe(row, db);
        var save = new SaveCtx { Db = db, Event = ctx.Event, Me = ctx.Me, Data = [], Body = new Dictionary<string, object?>(), Existing = Snapshot(row), Row = row };
        if (kind.BeforeDelete is not null) await kind.BeforeDelete(save);
        // Conditional: only the request that actually removes it logs it
        // The table name comes from the model (never from the request); the id is a parameter
        var sql = "DELETE FROM \"" + db.Model.FindEntityType(kind.Entity)!.GetTableName() + "\" WHERE \"id\" = {0}";
        var n = await db.Database.ExecuteSqlRawAsync(sql, id);
        if (n > 0)
        {
            Log(ctx, "deleted", kind, id, $"Removed {kind.Noun}: {what}");
            db.Entry(row).State = EntityState.Detached;
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return n > 0;
    }

    private static string Summary(RecordKind kind, string verb, string what, IReadOnlyDictionary<string, object?> row, IReadOnlyDictionary<string, object?>? before) =>
        kind.Summary?.Invoke(verb, what, row, before) ?? $"{verb} {kind.Noun}: {what}";

    private void Log(RecordCtx ctx, string action, RecordKind kind, string id, string summary) =>
        db.Activities.Add(new Activity { EventId = ctx.Event.Id, UserId = ctx.Me.Id, Action = action, Entity = kind.EntityName, EntityId = id, Summary = summary });
}
