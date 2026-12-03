using NordicEvents.Web.Services.Guides;

namespace NordicEvents.Web.Pages.Guide;

// What _GuidePage needs: the built guide, plus how this copy is being shown (public link or team preview).
// EditUrl and EventUrl are set only for the team's preview by someone who may edit: the page then offers "Edit on the page".
public sealed record GuidePage(GuideView View, string? City, string Version, string? VersionUrl, string? PreviewBack = null, string? EditUrl = null, bool LinkOn = true, string? EventUrl = null);
