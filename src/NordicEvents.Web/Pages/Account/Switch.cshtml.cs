using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Account;

// Log in as someone else (admins: any active login, including the example accounts), or back to the admin who
// switched. Logged in the activity log; while switched, every change is logged as done by the admin (AppDb).
public class SwitchModel(AppDb db) : AppPage(db)
{
    public IActionResult OnGet() => Redirect("/");

    private IActionResult Home(string? back) => LocalRedirect(!string.IsNullOrEmpty(back) && Url.IsLocalUrl(back) && !back.StartsWith("/account", StringComparison.Ordinal) ? back : "/");

    public async Task<IActionResult> OnPostAsync(string userId, string? back)
    {
        if (!ExampleAccounts.MayLogInAs(User)) return StatusCode(StatusCodes.Status403Forbidden);
        var target = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && u.Active);
        if (target is null) return StatusCode(StatusCodes.Status403Forbidden);
        // The person who started it stays the same however many times they switch
        var fromId = ExampleAccounts.SwitchedFrom(User) ?? Me.Id;
        var fromName = ExampleAccounts.SwitchedFromName(User) ?? Me.Name;
        if (target.Id == fromId) return await OnPostBackAsync(back);
        Db.Activities.Add(new() { UserId = fromId, Action = "switched_account", Entity = "Account", EntityId = target.Id, Summary = $"Logged in as {target.Name} ({Fmt.Label(target.Role)})" });
        await Db.SaveChangesAsync();
        await ExampleAccounts.SignInAsync(HttpContext, target, fromId, fromName);
        TempData["Flash"] = $"You're now logged in as {target.Name}. You see exactly what they see and can change things for them.";
        return Home(back);
    }

    public async Task<IActionResult> OnPostBackAsync(string? back)
    {
        if (ExampleAccounts.SwitchedFrom(User) is not { } fromId) return Redirect("/");
        var original = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == fromId && u.Active && u.Role == Role.Admin);
        if (original is null)
        {
            await HttpContext.SignOutAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
            return Redirect("/login");
        }
        Db.Activities.Add(new() { UserId = original.Id, Action = "switched_account", Entity = "Account", EntityId = original.Id, Summary = $"Back to their own account (was logged in as {Me.Name})" });
        await Db.SaveChangesAsync();
        await ExampleAccounts.SignInAsync(HttpContext, original);
        TempData["Flash"] = $"Back to your own account, {original.Name}.";
        return Home(back);
    }
}
