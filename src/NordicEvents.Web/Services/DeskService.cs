using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

// Event desk at the venue (the Node app's server/routes/desk.js): arrivals, session attendance (CPD) and walk-ins,
// by badge scan, typed code or name. One action per request, so the device's offline queue sends them all the same way.
// - `ref` is made on the device. The first time a ref arrives it is done and the answer saved (DeskScan); the same ref
//   again - a retry, the queue resending - gets the saved answer and writes nothing.
// - `at` is when the desk scanned the badge. A check-in keeps the earliest time it hears of.
// - Two desks scanning the same person: one conditional update wins; the other is told "already checked in at … by …".
// - Answers the desk can act on (cancelled ticket, unknown badge, already registered) come back with ok: false.
public class DeskService(AppDb db)
{
    public sealed class WalkInInput
    {
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Organisation { get; set; }
        public string? PractitionerType { get; set; }
        public string? Payment { get; set; }
        public JsonElement? Total { get; set; }
        public string? Dietary { get; set; }
        public bool MarketingConsent { get; set; }
    }

    public sealed class DeskRequest
    {
        public string? Ref { get; set; }
        public string? Kind { get; set; }
        public string? At { get; set; }
        public string? AttendeeId { get; set; }
        public string? Code { get; set; }
        public string? SessionId { get; set; }
        public WalkInInput? WalkIn { get; set; }
    }

    private sealed class Refusal(string outcome, string message, string? attendeeId = null) : Exception(message)
    {
        public string Outcome { get; } = outcome;
        public string? AttendeeId { get; } = attendeeId;
    }

    private static readonly string[] Kinds = ["checkin", "session", "walkin"];
    private static readonly Regex RefPattern = new(@"^[\w.:-]{8,80}$");
    private static string Name(Attendee a) => $"{a.FirstName} {a.LastName}";

    // Badge codes are printed in capitals; scanners and people may add spaces, dashes or a prefix
    public static string NormaliseCode(string? code) =>
        Regex.Replace(Regex.Replace((code ?? "").ToUpperInvariant(), "^NE[:-]?", ""), "[^A-Z0-9]", "");

    // The device's scan time, unless its clock is clearly wrong (in the future, or days old)
    public static DateTime ScanTime(string? at, DateTime now)
    {
        if (!DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)) return now;
        var u = t.UtcDateTime;
        return u > now.AddMinutes(2) || u < now.AddDays(-3) ? now : u;
    }

    // Who may run the desk for this event: the event team, or finance with full access; a custom grant needs attendees: edit
    public static string? Refused(CurrentUser me, EventRights r)
    {
        if (!Access.CanEdit(me.Role)) return "Read-only logins can't use the Event desk";
        if (r.Custom && !r.Edits("attendees")) return "Ask the event admin for permission to run the Event desk";
        if (me.Role == Role.Finance && !r.Full) return "Only the event team can check in delegates";
        return null;
    }

    // Why this registration can't come in, or null if it can
    public static (string Outcome, string Message)? Blocked(Attendee a)
    {
        if (a.Payment == PaymentStatus.Cancelled || a.Status == RegistrationStatus.Cancelled) return ("cancelled", $"{Name(a)}'s ticket is cancelled - send them to the help desk");
        if (a.Payment == PaymentStatus.RecordingsOnly) return ("recordings", $"{Name(a)} bought the recordings only - no ticket for the venue");
        if (a.Status == RegistrationStatus.Waitlisted) return ("waitlist", $"{Name(a)} is on the waiting list - check with the event lead");
        if (a.Status == RegistrationStatus.Invited) return ("invited", $"{Name(a)} was invited but hasn't registered - register them first");
        return null;
    }

    // What the desk screen needs about one delegate (money only for those who may see it)
    public static Dictionary<string, object?> Shown(Attendee a, bool money) => new()
    {
        ["id"] = a.Id, ["firstName"] = a.FirstName, ["lastName"] = a.LastName, ["badgeName"] = a.BadgeName, ["email"] = a.Email,
        ["organisation"] = a.Organisation, ["ticketType"] = a.TicketType, ["orderNo"] = a.OrderNo, ["badgeCode"] = a.BadgeCode,
        ["status"] = Fmt.Code(a.Status), ["payment"] = Fmt.Code(a.Payment), ["checkedInAt"] = a.CheckedInAt, ["checkedInBy"] = a.CheckedInBy,
        ["isWalkIn"] = a.IsWalkIn, ["days"] = a.Days is null ? null : JsonDocument.Parse(a.Days).RootElement.Clone(),
        ["total"] = money ? a.Total : null, ["currency"] = a.Currency,
    };

    private async Task<Attendee> FindAsync(string eventId, DeskRequest body)
    {
        if (!string.IsNullOrEmpty(body.AttendeeId) && await db.Attendees.FirstOrDefaultAsync(a => a.Id == body.AttendeeId && a.EventId == eventId) is { } byId) return byId;
        var c = NormaliseCode(body.Code);
        if (c.Length > 0)
        {
            if (await db.Attendees.FirstOrDefaultAsync(a => a.BadgeCode == c && a.EventId == eventId) is { } byCode) return byCode;
            var other = await (from a in db.Attendees join e in db.Events on a.EventId equals e.Id where a.BadgeCode == c select e.Name).FirstOrDefaultAsync();
            if (other is not null) throw new Refusal("other_event", $"That badge is for {other}, not this event");
        }
        throw new Refusal("not_found", !string.IsNullOrEmpty(body.Code) ? "No badge with that code at this event - look them up by name" : "Delegate not found at this event");
    }

    private void Log(string eventId, CurrentUser me, string action, string entity, string? entityId, string summary) =>
        db.Activities.Add(new Activity { EventId = eventId, UserId = me.Id, Action = action, Entity = entity, EntityId = entityId, Summary = summary });

    private async Task<Dictionary<string, object?>> CheckInAsync(Event e, DeskRequest body, DateTime at, CurrentUser me, bool money)
    {
        var a = await FindAsync(e.Id, body);
        if (Blocked(a) is { } stop) throw new Refusal(stop.Outcome, stop.Message, a.Id);
        var won = await db.Attendees.Where(x => x.Id == a.Id && (x.Status == RegistrationStatus.Registered || x.Status == RegistrationStatus.NoShow))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, RegistrationStatus.CheckedIn).SetProperty(x => x.CheckedInAt, at).SetProperty(x => x.CheckedInBy, me.Name));
        if (won > 0) Log(e.Id, me, "checked_in", "Attendee", a.Id, $"Checked in {Name(a)}");
        // Someone (another desk, or this one before a dropped connection) got there first: keep the earliest time
        else await db.Attendees.Where(x => x.Id == a.Id && (x.CheckedInAt == null || x.CheckedInAt > at)).ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedInAt, at));
        var row = await db.Attendees.AsNoTracking().FirstAsync(x => x.Id == a.Id);
        return new()
        {
            ["outcome"] = won > 0 ? "checked_in" : "already",
            ["message"] = won > 0 ? $"{Name(row)} checked in"
                : $"{Name(row)} was already checked in at {Tz.Time(row.CheckedInAt, e.Timezone)}{(row.CheckedInBy is null ? "" : $" by {row.CheckedInBy}")}",
            ["attendee"] = Shown(row, money),
        };
    }

    private async Task<Dictionary<string, object?>> SessionAsync(Event e, DeskRequest body, DateTime at, CurrentUser me, bool money)
    {
        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == body.SessionId && s.EventId == e.Id) ?? throw new UserError("Pick the session you are scanning for");
        var a = await FindAsync(e.Id, body);
        if (Blocked(a) is { } stop) throw new Refusal(stop.Outcome, stop.Message, a.Id);
        var id = Ids.New();
        var made = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SessionAttendance" ("id", "sessionId", "attendeeId", "scannedAt", "scannedBy", "createdAt")
            VALUES ({id}, {session.Id}, {a.Id}, ({DateTime.SpecifyKind(at, DateTimeKind.Utc)} AT TIME ZONE 'UTC'), {me.Name}, now() AT TIME ZONE 'UTC')
            ON CONFLICT ("sessionId", "attendeeId") DO NOTHING
            """);
        if (made > 0) Log(e.Id, me, "attended", "Session", session.Id, $"{Name(a)} attended {session.Title}");
        else await db.SessionAttendance.Where(x => x.SessionId == session.Id && x.AttendeeId == a.Id && x.ScannedAt > at).ExecuteUpdateAsync(s => s.SetProperty(x => x.ScannedAt, at));
        var row = await db.SessionAttendance.AsNoTracking().FirstAsync(x => x.SessionId == session.Id && x.AttendeeId == a.Id);
        var cpd = session.CpdPoints is { } p ? $" ({p:0.#} CPD)" : "";
        return new()
        {
            ["outcome"] = made > 0 ? "attended" : "already_attended",
            ["message"] = made > 0 ? $"{Name(a)} is in {session.Title}{cpd}{(a.Status != RegistrationStatus.CheckedIn ? " - not checked in at the desk yet" : "")}"
                : $"{Name(a)} was already scanned into {session.Title} at {Tz.Time(row.ScannedAt, e.Timezone)}",
            ["sessionId"] = session.Id,
            ["attendance"] = new Dictionary<string, object?> { ["attendeeId"] = row.AttendeeId, ["scannedAt"] = row.ScannedAt, ["scannedBy"] = row.ScannedBy },
            ["attendee"] = Shown(a, money),
        };
    }

    private static string? Clean(string? v, int max = 200) => string.IsNullOrWhiteSpace(v) ? null : v.Trim()[..Math.Min(v.Trim().Length, max)];

    private async Task<Dictionary<string, object?>> WalkInAsync(Event e, DeskRequest body, DateTime at, CurrentUser me, bool money)
    {
        var w = body.WalkIn ?? new WalkInInput();
        var first = Clean(w.FirstName, 80);
        var last = Clean(w.LastName, 80);
        if (first is null || last is null) throw new UserError("First and last name are needed");
        var email = Clean(w.Email)?.ToLowerInvariant();
        if (email is not null && !Records.Kinds.Email.IsMatch(email)) throw new UserError("That email address doesn't look right");
        if (email is not null && await db.Attendees.AsNoTracking().FirstOrDefaultAsync(x => x.EventId == e.Id && x.Email == email) is { } dupe)
            throw new Refusal("duplicate", $"{Name(dupe)} is already registered with that email - check them in instead", dupe.Id);
        var payment = w.Payment switch { "PENDING" => PaymentStatus.Pending, "FOC" => PaymentStatus.Foc, _ => PaymentStatus.Paid };
        decimal? total = null;
        if (money && w.Total is { } t && (t.ValueKind == JsonValueKind.Number ? t.TryGetDecimal(out var n) : decimal.TryParse(t.GetString(), System.Globalization.NumberStyles.Number, Values.Inv, out n)) && n >= 0) total = n;
        var row = new Attendee
        {
            EventId = e.Id, FirstName = first, LastName = last, Email = email, Phone = Clean(w.Phone, 40), Organisation = Clean(w.Organisation),
            PractitionerType = Clean(w.PractitionerType, 80), Dietary = Clean(w.Dietary), MarketingConsent = w.MarketingConsent, Payment = payment,
            Total = total, Currency = total is null ? null : e.Currency, Country = e.Country, TicketType = "Walk-in", IsWalkIn = true,
            Status = RegistrationStatus.CheckedIn, CheckedInAt = at, CheckedInBy = me.Name, VmsMatchStatus = "NOT_SYNCED",
        };
        db.Attendees.Add(row);
        Log(e.Id, me, "checked_in", "Attendee", row.Id, $"Walk-in {Name(row)} registered and checked in");
        await db.SaveChangesAsync();
        var saved = await db.Attendees.AsNoTracking().FirstAsync(x => x.Id == row.Id); // with its badge code
        return new() { ["outcome"] = "walk_in", ["message"] = $"{Name(row)} registered and checked in", ["attendee"] = Shown(saved, money) };
    }

    // Returns (status code, answer)
    public async Task<(int Status, object Answer)> HandleAsync(string eventId, DeskRequest body, CurrentUser me)
    {
        if (!RefPattern.IsMatch(body.Ref ?? "")) return (400, new { error = "Desk reference missing - reload the Event desk" });
        if (!Kinds.Contains(body.Kind)) return (400, new { error = "Unknown desk action" });
        var e = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId);
        if (e is null) return (404, new { error = "Event not found" });
        var rights = await Access.ForEventAsync(db, me, e.Id);
        if (Refused(me, rights) is { } no) return (403, new { error = no });

        async Task<object?> Replay()
        {
            var saved = await db.DeskScans.AsNoTracking().FirstOrDefaultAsync(s => s.Ref == body.Ref);
            if (saved is null) return null;
            if (saved.EventId != e.Id) return new Dictionary<string, object?> { ["error"] = "That desk reference belongs to another event" };
            var answer = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(saved.Result, Json.Options) ?? [];
            var outp = answer.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
            outp["ok"] = true; outp["replay"] = true;
            return outp;
        }
        if (await Replay() is { } first) return (first is Dictionary<string, object?> d && d.ContainsKey("error") ? 400 : 200, first);

        var at = ScanTime(body.At, DateTime.UtcNow);
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            // Claim the ref first: a second request with the same ref waits here, then finds it taken
            const string empty = "{}";
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "DeskScan" ("ref", "eventId", "kind", "result", "userId", "createdAt") VALUES ({body.Ref}, {e.Id}, {body.Kind}, {empty}::jsonb, {me.Id}, now() AT TIME ZONE 'UTC')
                ON CONFLICT ("ref") DO NOTHING
                """);
            if (claimed == 0)
            {
                await tx.RollbackAsync();
                return (200, await Replay() ?? new { ok = false, outcome = "busy", message = "Still sending - try again" });
            }
            var result = body.Kind switch
            {
                "checkin" => await CheckInAsync(e, body, at, me, rights.Money),
                "session" => await SessionAsync(e, body, at, me, rights.Money),
                _ => await WalkInAsync(e, body, at, me, rights.Money),
            };
            var json = JsonSerializer.Serialize(result, Json.Options);
            var attendeeId = (result.GetValueOrDefault("attendee") as Dictionary<string, object?>)?.GetValueOrDefault("id") as string;
            await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "DeskScan" SET "result" = {json}::jsonb, "attendeeId" = {attendeeId} WHERE "ref" = {body.Ref}""");
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            result["ok"] = true;
            return (200, result);
        }
        catch (Refusal r)
        {
            await tx.RollbackAsync();
            return (200, new Dictionary<string, object?> { ["ok"] = false, ["outcome"] = r.Outcome, ["message"] = r.Message, ["attendeeId"] = r.AttendeeId });
        }
        catch (UserError u)
        {
            await tx.RollbackAsync();
            return (400, new { error = u.Message });
        }
    }

    // Take someone off a session (scanned into the wrong room)
    public async Task<(int Status, object Answer)> RemoveFromSessionAsync(string eventId, string sessionId, string attendeeId, CurrentUser me)
    {
        var rights = await Access.ForEventAsync(db, me, eventId);
        if (Refused(me, rights) is { } no) return (403, new { error = no });
        var row = await (from x in db.SessionAttendance
                         join s in db.Sessions on x.SessionId equals s.Id
                         join a in db.Attendees on x.AttendeeId equals a.Id
                         where x.SessionId == sessionId && x.AttendeeId == attendeeId && s.EventId == eventId
                         select new { x.Id, s.Title, a.FirstName, a.LastName }).FirstOrDefaultAsync();
        if (row is null) return (404, new { error = "That delegate is not on this session" });
        await using var tx = await db.Database.BeginTransactionAsync();
        if (await db.SessionAttendance.Where(x => x.Id == row.Id).ExecuteDeleteAsync() > 0)
        {
            Log(eventId, me, "removed", "Session", sessionId, $"Took {row.FirstName} {row.LastName} off {row.Title}");
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return (200, new { ok = true });
    }

    // After printing: mark the badges printed (one activity row for the batch)
    public async Task<(int Status, object Answer)> BadgesPrintedAsync(string eventId, IReadOnlyCollection<string> ids, CurrentUser me)
    {
        if (ids.Count == 0) return (400, new { error = "Pick the badges that printed" });
        var rights = await Access.ForEventAsync(db, me, eventId);
        if (Refused(me, rights) is { } no) return (403, new { error = no });
        var list = ids.Take(2000).ToList();
        await using var tx = await db.Database.BeginTransactionAsync();
        var n = await db.Attendees.Where(a => list.Contains(a.Id) && a.EventId == eventId && a.BadgePrinted != YesNoTbc.Yes)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.BadgePrinted, YesNoTbc.Yes));
        if (n > 0)
        {
            Log(eventId, me, "updated", "Attendee", null, $"Printed {n} name badge{(n == 1 ? "" : "s")}");
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return (200, new { count = n });
    }
}
