using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One row of a place's list, such as a Settings section or Security's Shared links, whose words are read each time for the language in force.</summary>
/// <param name="name">The list's words for it.</param>
/// <param name="icon">The interface icon its row and its pane's tile draw.</param>
/// <param name="screen">The screen that shows it: the place itself, or a screen of its own drawn in the same frame.</param>
/// <param name="automationId">Its row's automation id, which no language changes.</param>
/// <param name="startsGroup">Whether a hairline sets it apart from the rows above it, listed as a <see cref="Rule"/> of its own before it.</param>
internal sealed class PlaceSection(Func<string> name, string icon, DestinationKind screen, string automationId, bool startsGroup = false)
{
    /// <summary>A heading among Security's findings, such as Reused, which names the rows under it and is never chosen.</summary>
    internal static PlaceSection Heading(string kind) => new(() => kind, string.Empty, DestinationKind.Recommendations, string.Empty) { IsHeading = true };

    /// <summary>The hairline between groups of rows: an item of the list's own, never chosen, so no row's selection covers it.</summary>
    internal static PlaceSection Rule() => new(() => string.Empty, string.Empty, DestinationKind.Recommendations, string.Empty) { IsHeading = true, IsRule = true };

    /// <summary>The list as drawn: each section, with a <see cref="Rule"/> before each that starts a group.</summary>
    internal static IReadOnlyList<PlaceSection> Listed(IEnumerable<PlaceSection> sections) =>
        [.. sections.SelectMany(section => section.StartsGroup ? [Rule(), section] : new[] { section })];

    /// <summary>A finding's row in Security's list, opening its page under Findings (210).</summary>
    internal static PlaceSection Of(Security.FindingRow finding)
    {
        ArgumentNullException.ThrowIfNull(finding);

        return new(() => finding.Title, finding.Icon, DestinationKind.Recommendations, "Finding:" + finding.Key) { Finding = finding };
    }

    /// <summary>Whether it is a heading over rows, or a rule between them, rather than a row.</summary>
    internal bool IsHeading { get; private init; }

    /// <summary>Whether it is the hairline between groups.</summary>
    internal bool IsRule { get; private init; }

    /// <summary>Whether it is a heading's words.</summary>
    internal bool IsTitledHeading => IsHeading && !IsRule;

    /// <summary>The finding it opens, or null for a section.</summary>
    internal Security.FindingRow? Finding { get; private init; }

    /// <summary>What its row says at its end, such as a finding's vault.</summary>
    internal string Sub => Finding?.Sub ?? string.Empty;

    /// <summary>Whether its words are a machine name, drawn in the monospace.</summary>
    internal bool IsMachineName => Finding?.IsMachineName == true;

    /// <summary>Whether a row's words are muted, as a dismissed finding's are.</summary>
    internal bool IsMuted => Finding?.IsDismissed == true;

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
    public static PlaceSection General { get; } = new(() => Strings.General, "sliders", DestinationKind.Settings, "SectionGeneral");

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
