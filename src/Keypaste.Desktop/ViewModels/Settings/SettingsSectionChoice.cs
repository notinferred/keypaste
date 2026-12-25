using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Settings;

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
