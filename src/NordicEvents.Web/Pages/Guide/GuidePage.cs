using NordicEvents.Web.Services.Guides;

namespace NordicEvents.Web.Pages.Guide;

// What _GuidePage needs: the built guide, plus how this copy is being shown (public link or team preview)
public sealed record GuidePage(GuideView View, string? City, string Version, string? VersionUrl, string? PreviewBack = null, string? EditUrl = null, bool LinkOn = true);
