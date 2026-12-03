using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Pages;

// Username (or email) + password. Same users and bcrypt hashes as the Node app.
// The form's own check is done by hand: a login page left open across a redeploy (or for hours) gets a fresh form
// and a plain message instead of a "400" error page.
[AllowAnonymous]
[IgnoreAntiforgeryToken]
public class LoginModel(AppDb db, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public string? Error { get; set; }

    public IActionResult OnGet() => User.Identity?.IsAuthenticated == true ? LocalRedirect(SafeReturn()) : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await antiforgery.IsRequestValidAsync(HttpContext)) { Error = "This login page had expired. Please sign in again."; Password = ""; return Page(); }
        var name = Username.Trim().ToLowerInvariant();
        if (name.Length == 0 || Password.Length == 0) { Error = "Enter your username and password"; return Page(); }
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Active && (u.Username.ToLower() == name || u.Email.ToLower() == name));
        // Same answer for an unknown user and a wrong password
        if (user is null || !BCrypt.Net.BCrypt.Verify(Password, user.PasswordHash))
        {
            if (user is not null)
            {
                db.Activities.Add(new() { UserId = user.Id, Action = "sign_in_failed", Entity = "Account", Summary = "An incorrect password was entered for this account." });
                await db.SaveChangesAsync();
            }
            Error = "Wrong username or password";
            return Page();
        }
        db.Activities.Add(new() { UserId = user.Id, Action = "signed_in", Entity = "Account", Summary = "Signed in to Nordic Events." });
        await db.SaveChangesAsync();

        await NordicEvents.Web.Security.ExampleAccounts.SignInAsync(HttpContext, user);
        return LocalRedirect(SafeReturn());
    }

    private string SafeReturn() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/";
}
