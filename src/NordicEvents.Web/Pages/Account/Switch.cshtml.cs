using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Account;

// Switch to an example account (View as), or back to the admin who switched. Logged in the activity log.
public class SwitchModel(AppDb db, IConfiguration config) : AppPage(db)
{
    public IActionResult OnGet() => Redirect("/");

    private IActionResult Home(string? back) => LocalRedirect(!string.IsNullOrEmpty(back) && Url.IsLocalUrl(back) && !back.StartsWith("/account", StringComparison.Ordinal) ? back : "/");

    public async Task<IActionResult> OnPostAsync(string userId, string? back)
    {
        if (!ExampleAccounts.MaySwitch(User, config)) return StatusCode(StatusCodes.Status403Forbidden);
        var target = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (target is null || !ExampleAccounts.IsExample(target)) return StatusCode(StatusCodes.Status403Forbidden);
        // The person who started it stays the same however many times they switch
        var fromId = ExampleAccounts.SwitchedFrom(User) ?? Me.Id;
        var fromName = ExampleAccounts.SwitchedFromName(User) ?? Me.Name;
        if (target.Id == fromId) return await OnPostBackAsync(back);
        Db.Activities.Add(new() { UserId = fromId, Action = "switched_account", Entity = "Account", EntityId = target.Id, Summary = $"Viewing Nordic Events as {target.Name} ({Fmt.Label(target.Role)})" });
        await Db.SaveChangesAsync();
        await ExampleAccounts.SignInAsync(HttpContext, target, fromId, fromName);
        TempData["Flash"] = $"You're now seeing Nordic Events as {target.Name} ({Fmt.Label(target.Role)}).";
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
        Db.Activities.Add(new() { UserId = original.Id, Action = "switched_account", Entity = "Account", EntityId = original.Id, Summary = $"Back to their own account (was viewing as {Me.Name})" });
        await Db.SaveChangesAsync();
        await ExampleAccounts.SignInAsync(HttpContext, original);
        TempData["Flash"] = $"Back to your own account, {original.Name}.";
        return Home(back);
    }
}
