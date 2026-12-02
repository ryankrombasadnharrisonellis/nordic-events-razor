namespace NordicEvents.Web.Data;

public static class ActivityNames
{
    public static string Label(string value) => value switch
    {
        "CatalogueList" => "Packing checklist",
        "CatalogueListItem" => "Packing checklist item",
        "EventTask" => "Task",
        "EventKitItem" => "Event material",
        "User" => "Staff account",
        "PasswordHash" => "Password",
        "sign_in_failed" => "Failed sign-in",
        _ => Lib.Fmt.Label(System.Text.RegularExpressions.Regex.Replace(value, "([a-z0-9])([A-Z])", "$1 $2"))
    };
}
