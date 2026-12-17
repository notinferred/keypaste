using Avalonia;
using Avalonia.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The tray menu as DESIGN draws it: a status row, then Open keypaste, Generate password and Lock, then Settings…, then Quit
/// keypaste; Lock offered only while it can act, a template image in the macOS menu bar, and the icon listed where Avalonia gives
/// it to the system.
/// </summary>
[Trait("Level", "UI")]
public sealed class AppTrayTests
{
    [Fact]
    public Task Each_item_does_its_one_thing_and_Lock_and_the_status_row_follow_the_session() => HeadlessSession.On(() =>
    {
        var open = false;
        var generated = 0;
        var settings = 0;
        var unlocked = true;
        var quit = false;

        using var tray = new AppTray(
            Application.Current!,
            () => open = true,
            () => generated++,
            () => unlocked = false,
            () => unlocked,
            () => settings++,
            () => quit = true,
            () => AppTray.Status(unlocked ? ["Personal"] : []));
        var rows = tray.Menu.Items.Select(item => item is NativeMenuItemSeparator ? "-" : ((NativeMenuItem)item).Header!).ToArray();
        var items = tray.Menu.Items.OfType<NativeMenuItem>().Where(item => item is not NativeMenuItemSeparator).ToDictionary(item => item.Header!, StringComparer.Ordinal);

        Assert.Equal(["Personal unlocked", "-", AppTray.OpenHeader, AppTray.GenerateHeader, AppTray.LockHeader, "-", AppTray.SettingsHeader, "-", AppTray.QuitHeader], rows);
        Assert.False(items["Personal unlocked"].IsEnabled, "the status row answers a click");
        Assert.True(items[AppTray.LockHeader].IsEnabled);

        items[AppTray.LockHeader].Command!.Press();
        tray.Refresh();
        Assert.False(unlocked);
        Assert.False(items[AppTray.LockHeader].IsEnabled);
        Assert.Equal("Locked", tray.Menu.Items.OfType<NativeMenuItem>().First().Header);

        items[AppTray.OpenHeader].Command!.Press();
        items[AppTray.GenerateHeader].Command!.Press();
        items[AppTray.SettingsHeader].Command!.Press();
        items[AppTray.QuitHeader].Command!.Press();
        Assert.True(open);
        Assert.Equal((1, 1), (generated, settings));
        Assert.True(quit);

        Assert.False(tray.IsShown);
        tray.Show(true);
        Assert.True(tray.IsShown);
        Assert.Equal(OperatingSystem.IsMacOS(), MacOSProperties.GetIsTemplateIcon(tray.Icon!));
        tray.Show(false);
        Assert.False(tray.IsShown);
    });

    [Fact]
    public void The_status_row_names_the_one_vault_unlocked_or_counts_them() =>
        Assert.Equal(
            ["Locked", "Personal unlocked", "2 vaults unlocked"],
            new[] { AppTray.Status([]), AppTray.Status(["Personal"]), AppTray.Status(["Personal", "Work"]) });

    /// <summary>
    /// Avalonia 12.1.3 and later hand the system only an icon listed in the application's <see cref="TrayIcon.IconsProperty"/>;
    /// one merely made shows nowhere. The real icon needs a real desktop, so this holds the listing that makes it.
    /// </summary>
    [Fact]
    public Task The_icon_is_listed_on_the_application_from_its_first_showing_until_disposed() => HeadlessSession.On(() =>
    {
        var application = Application.Current!;
        var tray = new AppTray(application, () => { }, () => { }, () => { }, () => false, () => { }, () => { }, () => "Locked");

        tray.Show(false);
        Assert.Null(tray.Icon);

        tray.Show(true);
        Assert.Contains(tray.Icon!, TrayIcon.GetIcons(application)!);

        var icon = tray.Icon!;
        tray.Show(false);
        tray.Show(true);
        Assert.Single(TrayIcon.GetIcons(application)!, listed => ReferenceEquals(listed, icon));

        tray.Dispose();
        Assert.DoesNotContain(icon, TrayIcon.GetIcons(application)!);
    });

    /// <summary>The mark sits unboxed in the tray, in the ink the system's taskbar or panel asks for, changed in place when the theme changes.</summary>
    [Fact]
    public Task The_icon_takes_the_ink_the_tray_asks_for() => HeadlessSession.On(() =>
    {
        using var tray = new AppTray(Application.Current!, () => { }, () => { }, () => { }, () => false, () => { }, () => { }, () => "Locked");
        tray.Show(true);
        var light = tray.Icon!.Icon;

        tray.DarkInk = true;
        var dark = tray.Icon!.Icon;
        Assert.NotSame(light, dark);

        tray.DarkInk = true;
        Assert.Same(dark, tray.Icon!.Icon);
    });

    [Theory]
    [InlineData("keypaste-tray-light.ico")]
    [InlineData("keypaste-tray-dark.ico")]
    [InlineData("keypaste-tray-light.png")]
    [InlineData("keypaste-tray-dark.png")]
    [InlineData("keypaste-menu-bar.png")]
    public Task Each_platform_s_tray_image_is_bundled(string name) => HeadlessSession.On(() =>
        Assert.True(Avalonia.Platform.AssetLoader.Exists(new Uri("avares://keypaste-app/Assets/" + name)), name));
}
