using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages;

// Who sees what: the one table of what each login type can see and change (Security/Access.cs WhoSeesWhat), shown
// to everyone, like the Design & Marketing Hub's "Who sees what" table. Read only: the table is changed in code.
public class AccessModel(AppDb db) : AppPage(db)
{
    public static readonly Role[] Columns = [Role.Admin, Role.EventManager, Role.Staff, Role.Finance, Role.Viewer];

    public static Cell CellFor(Role role, string area) =>
        Access.FullRoles.Contains(role) ? new(Level.Edit) : WhoSeesWhat.Tabs[role][area];

    public static (string Text, string Tone) Badge(Level level) => level switch
    {
        Level.Edit => ("Can change", "green"),
        Level.View => ("Can see", "blue"),
        _ => ("Hidden", "grey"),
    };

    public void OnGet() { }
}
