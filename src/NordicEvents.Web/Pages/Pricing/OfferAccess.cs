using NordicEvents.Web.Security;

namespace NordicEvents.Web.Pages.Pricing;

// Offer sheets carry prices: seeing one needs the event's money and Pricing & orders; changing one needs to edit Pricing & orders
public static class OfferAccess
{
    public static bool Sees(EventRights r) => r.Money && r.Sees("sales");
    public static bool Edits(CurrentUser me, EventRights r) => Sees(r) && r.Edits("sales") && Access.CanEdit(me.Role);
}
