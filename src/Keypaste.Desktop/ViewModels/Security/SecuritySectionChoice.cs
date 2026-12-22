using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>Security's list: the vault's findings, then the links it shared and the activity log (DESIGN, final 202, 210, 211).</summary>
internal static class SecuritySectionChoice
{
    public static PlaceSection Findings { get; } = new(() => Strings.Findings, "scan", DestinationKind.Recommendations, "SectionFindings");

    public static PlaceSection SharedLinks { get; } = new(() => Strings.SharedLinks, "link", DestinationKind.Sharing, "SectionSharedLinks", startsGroup: true);

    public static PlaceSection ActivityLog { get; } = new(() => Strings.ActivityLog, "activity", DestinationKind.Log, "SectionActivityLog");

    public static IReadOnlyList<PlaceSection> All { get; } = [Findings, SharedLinks, ActivityLog];
}
