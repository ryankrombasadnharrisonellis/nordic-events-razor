using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;
using NordicEvents.Web.Services;
using Npgsql;

namespace NordicEvents.Web.Pages.Staff;

// A photo straight from a phone or camera (often 3-10 MB) must reach the page, so a too-big photo gets a message on the
// form instead of a bare 400 error page. The browser normally shrinks it first (site.js, input[data-photo]).
[RequestFormLimits(MultipartBodyLengthLimit = 25 * 1024 * 1024)]
[RequestSizeLimit(26 * 1024 * 1024)]
public class ProfileModel(AppDb db) : AppPage(db)
{
    public sealed class Input
    {
        [Required, StringLength(120)] public string Name { get; set; } = "";
        [Required, EmailAddress, StringLength(240)] public string Email { get; set; } = "";
        [StringLength(60)] public string? Username { get; set; }
        public string? Password { get; set; }
        [StringLength(120)] public string? JobTitle { get; set; }
        [StringLength(60)] public string? Phone { get; set; }
        [StringLength(100)] public string? HomeCity { get; set; }
        [StringLength(100)] public string? HomeCountry { get; set; }
        [StringLength(400)] public string? Dietary { get; set; }
        [StringLength(3000)] public string? Notes { get; set; }
        [StringLength(1000)] public string? PhotoUrl { get; set; }
        public IFormFile? Photo { get; set; }
        public bool RemovePhoto { get; set; }
    }

    [BindProperty] public Input Form { get; set; } = new();
    public User? Person { get; private set; }
    public bool CanCreate => Me.Role == Role.Admin;
    public bool CanEdit => Person is not null && Access.CanManageEvents(Me.Role);
    public bool ShowsNotes => CanEdit || Person?.Id == Me.Id;
    public bool Editing { get; private set; }
    public IReadOnlyList<(Event Event, AttendanceStatus Status, string? Role)> Events { get; private set; } = [];

    // Access panel (admins only, Ryan 3 Dec): the login type and logging in as the person. What each login type can do
    // is one table for every event (Security/Access.cs WhoSeesWhat, shown on /access).
    public bool CanChangeRole => Person is not null && Me.Role == Role.Admin && Person.Id != Me.Id;
    public bool CanLogInAs => Person is not null && Person.Id != Me.Id && ExampleAccounts.MayLogInAs(User);
    public static readonly Role[] RoleOrder = [Role.Staff, Role.Finance, Role.Viewer, Role.EventManager, Role.Admin];

    public async Task<IActionResult> OnGetAsync(string id, bool edit)
    {
        if (id == "new")
        {
            if (!CanCreate) return StatusCode(403);
            Editing = true;
            return Page();
        }
        Person = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && u.Active);
        if (Person is null) return NotFound();
        if (edit && !CanEdit) return StatusCode(403);
        Editing = edit;
        Populate();
        await LoadEventsAsync();
        return Page();
    }

    private IActionResult BackToAccess(string message, bool problem = false)
    {
        if (problem) TempData["Problem"] = message; else Flash(message);
        return Redirect($"/staff/{Person!.Id}#access");
    }

    // Login type: admins only, never their own (so nobody locks themselves out), and never the last admin
    public async Task<IActionResult> OnPostRoleAsync(string id, Role role)
    {
        Person = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && u.Active);
        if (Person is null) return NotFound();
        if (!CanChangeRole || !Enum.IsDefined(role)) return StatusCode(403);
        var was = Person.Role;
        if (was == role) return BackToAccess("Nothing to change.");
        if (was == Role.Admin && !await Db.Users.AnyAsync(u => u.Id != id && u.Active && u.Role == Role.Admin))
            return BackToAccess($"{Person.Name} is the only admin. Make someone else an admin first.", problem: true);
        var n = await Db.Users.Where(u => u.Id == id && u.Role == was).ExecuteUpdateAsync(u => u.SetProperty(x => x.Role, role).SetProperty(x => x.UpdatedAt, DateTime.UtcNow));
        if (n == 0) return BackToAccess("Someone else changed this login at the same time. Check it and try again.", problem: true);
        Db.Activities.Add(new Activity { UserId = Me.Id, Action = "updated", Entity = "User", EntityId = id,
            Summary = $"Changed {Person.Name}'s login from {IndexModel.Logins[was].Text} to {IndexModel.Logins[role].Text}" });
        await Db.SaveChangesAsync();
        return BackToAccess($"{Person.Name} is now {(role is Role.Admin or Role.EventManager ? "an" : "a")} {IndexModel.Logins[role].Text.ToLowerInvariant()}. It applies straight away.");
    }

    public async Task<IActionResult> OnPostAsync(string id)
    {
        var creating = id == "new";
        if (!Access.CanManageEvents(Me.Role) || (creating && !CanCreate)) return StatusCode(403);
        Person = creating ? null : await Db.Users.FirstOrDefaultAsync(u => u.Id == id && u.Active);
        if (!creating && Person is null) return NotFound();
        Editing = true;
        var name = Clean(Form.Name);
        var email = Clean(Form.Email)?.ToLowerInvariant();
        var username = creating ? Clean(Form.Username)?.ToLowerInvariant() : Person!.Username;
        if (name is null) ModelState.AddModelError("Form.Name", "Enter a name.");
        if (creating && (username is null || !Regex.IsMatch(username, "^[a-z0-9][a-z0-9._-]{2,59}$")))
            ModelState.AddModelError("Form.Username", "Use 3–60 letters, numbers, dots, underscores or hyphens.");
        if (creating && (Form.Password is null || Form.Password.Length < 12 || Encoding.UTF8.GetByteCount(Form.Password) > 72))
            ModelState.AddModelError("Form.Password", "Use at least 12 characters and at most 72 bytes.");
        var enteredPhoto = Clean(Form.PhotoUrl);
        string? photo = ProfilePhoto.WebLink(enteredPhoto);
        if (enteredPhoto is not null && photo is null) ModelState.AddModelError("Form.PhotoUrl", "Enter a valid website address.");
        try { photo = await ProfilePhoto.UploadAsync(Form.Photo, HttpContext.RequestAborted) ?? photo; }
        catch (UserError ex) { ModelState.AddModelError("Form.Photo", ex.Message); }
        if (email is not null && await Db.Users.AnyAsync(u => u.Id != id && u.Email.ToLower() == email))
            ModelState.AddModelError("Form.Email", "That email is already in the staff directory.");
        if (creating && username is not null && await Db.Users.AnyAsync(u => u.Username == username))
            ModelState.AddModelError("Form.Username", "That username is already in use.");
        if (!ModelState.IsValid) return Page();

        var person = Person ?? new User { Username = username!, PasswordHash = BCrypt.Net.BCrypt.HashPassword(Form.Password!), Role = Role.Staff };
        person.Name = name!;
        person.Email = email!;
        person.JobTitle = Clean(Form.JobTitle);
        person.Phone = Clean(Form.Phone);
        person.HomeCity = Clean(Form.HomeCity);
        person.HomeCountry = Clean(Form.HomeCountry);
        person.Dietary = Clean(Form.Dietary);
        person.Notes = Clean(Form.Notes);
        if (Form.RemovePhoto && Form.Photo is null) person.PhotoUrl = null;
        else if (photo is not null) person.PhotoUrl = photo;
        if (creating) Db.Users.Add(person);
        Db.ChangeTracker.DetectChanges();
        if (creating || Db.Entry(person).State == EntityState.Modified)
        {
            Db.Activities.Add(new Activity { UserId = Me.Id, Action = creating ? "created" : "updated", Entity = "User",
                EntityId = person.Id, Summary = $"{(creating ? "Added" : "Updated")} staff member {person.Name}" });
        }
        try { await Db.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            ModelState.AddModelError("", "The email or username is already in use.");
            return Page();
        }
        Flash(creating ? "Staff member added." : "Staff profile saved.");
        return Redirect($"/staff/{person.Id}");
    }

    private void Populate()
    {
        var p = Person!;
        Form = new Input
        {
            Name = p.Name, Email = p.Email, JobTitle = p.JobTitle, Phone = p.Phone,
            HomeCity = p.HomeCity, HomeCountry = p.HomeCountry, Dietary = p.Dietary,
            Notes = ShowsNotes ? p.Notes : null, PhotoUrl = ProfilePhoto.WebLink(p.PhotoUrl),
        };
    }

    private async Task LoadEventsAsync()
    {
        var rows = await (from p in Db.EventStaff.AsNoTracking() join e in Db.Events.AsNoTracking() on p.EventId equals e.Id
                          where p.UserId == Person!.Id orderby e.StartDate descending
                          select new { Event = e, p.Status, p.EventRole }).ToListAsync();
        Events = rows.Where(r => Access.From(Me.Role, r.Event.OwnerId == Me.Id).Sees("staff"))
            .Select(r => (r.Event, r.Status, (string?)r.EventRole)).ToList();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
