using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

using NordicEvents.Web.Data;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages;

[AllowAnonymous]
public class LogoutModel(AppDb db) : PageModel
{
    public IActionResult OnGet() => Redirect("/login");

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            db.Activities.Add(new() { UserId = CurrentUser.From(User).Id, Action = "signed_out", Entity = "Account", Summary = "Signed out of Nordic Events." });
            await db.SaveChangesAsync();
        }
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Redirect("/login");
    }
}
