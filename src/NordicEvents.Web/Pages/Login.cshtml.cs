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
[AllowAnonymous]
public class LoginModel(AppDb db) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public string? Error { get; set; }

    public IActionResult OnGet() => User.Identity?.IsAuthenticated == true ? LocalRedirect(SafeReturn()) : Page();

    public async Task<IActionResult> OnPostAsync()
    {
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

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Role, user.Role.ToString()),
        };
        if (user.AvatarColor is not null) claims.Add(new("avatarColor", user.AvatarColor));
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)),
            new AuthenticationProperties { IsPersistent = true });
        return LocalRedirect(SafeReturn());
    }

    private string SafeReturn() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/";
}
