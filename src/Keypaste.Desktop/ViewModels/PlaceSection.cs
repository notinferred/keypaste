using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One row of a place's list, such as a Settings section or Security's Shared links, whose words are read each time for the language in force.</summary>
/// <param name="name">The list's words for it.</param>
/// <param name="icon">The interface icon its row and its pane's tile draw.</param>
/// <param name="screen">The screen that shows it: the place itself, or a screen of its own drawn in the same frame.</param>
/// <param name="automationId">Its row's automation id, which no language changes.</param>
/// <param name="startsGroup">Whether a hairline sets it apart from the rows above it.</param>
internal sealed class PlaceSection(Func<string> name, string icon, DestinationKind screen, string automationId, bool startsGroup = false)
{
    internal string Icon => icon;

    internal DestinationKind Screen => screen;

    internal string AutomationId => automationId;

    internal bool StartsGroup => startsGroup;

    internal string Title => name();

    public override string ToString() => name();
}

/// <summary>Settings' six sections, in the list's order (DESIGN, Settings place).</summary>
internal static class SettingsSectionChoice
{
    public static PlaceSection General { get; } = new(() => Strings.General, "settings", DestinationKind.Settings, "SectionGeneral");

    public static PlaceSection ThisVault { get; } = new(() => Strings.ThisVault, "lock", DestinationKind.Settings, "SectionThisVault");

    public static PlaceSection LockingAndPrivacy { get; } = new(() => Strings.LockingAndPrivacy, "eye-off", DestinationKind.Settings, "SectionLockingAndPrivacy");

    public static PlaceSection Browser { get; } = new(() => Strings.Browser, "globe", DestinationKind.Settings, "SectionBrowser");

    public static PlaceSection Account { get; } = new(() => Strings.Account, "user", DestinationKind.Settings, "SectionAccount");

    public static PlaceSection About { get; } = new(() => Strings.About, "info", DestinationKind.Settings, "SectionAbout");

    /// <summary>Every section, in the order the list reads; Diagnostics opens from About.</summary>
    public static IReadOnlyList<PlaceSection> All { get; } = [General, ThisVault, LockingAndPrivacy, Browser, Account, About];
}

/// <summary>Security's list: the vault's findings, then the links it shared and the activity log (DESIGN, final 202, 210, 211).</summary>
internal static class SecuritySectionChoice
{
    public static PlaceSection Findings { get; } = new(() => Strings.Findings, "scan", DestinationKind.Recommendations, "SectionFindings");

    public static PlaceSection SharedLinks { get; } = new(() => Strings.SharedLinks, "link", DestinationKind.Sharing, "SectionSharedLinks", startsGroup: true);

    public static PlaceSection ActivityLog { get; } = new(() => Strings.ActivityLog, "activity", DestinationKind.Log, "SectionActivityLog");

    public static IReadOnlyList<PlaceSection> All { get; } = [Findings, SharedLinks, ActivityLog];
}
