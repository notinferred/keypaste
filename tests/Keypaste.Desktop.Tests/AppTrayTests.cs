using Avalonia;
using Avalonia.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>The tray menu's Open, Search…, Lock and Quit, Lock offered only while it can act, a template image in the macOS menu bar, and the icon listed where Avalonia gives it to the system.</summary>
[Trait("Level", "UI")]
public sealed class AppTrayTests
{
    [Fact]
    public Task Each_item_does_its_one_thing_and_Lock_follows_the_session() => HeadlessSession.On(() =>
    {
        var open = false;
        var searched = 0;
        var unlocked = true;
        var quit = false;

        using var tray = new AppTray(Application.Current!, () => open = true, () => searched++, () => unlocked = false, () => unlocked, () => quit = true);
        var items = tray.Menu.Items.OfType<NativeMenuItem>().Where(item => item is not NativeMenuItemSeparator).ToDictionary(item => item.Header!, StringComparer.Ordinal);

        Assert.Equal(new[] { AppTray.OpenHeader, AppTray.SearchHeader, AppTray.LockHeader, AppTray.QuitHeader }, items.Keys.ToArray());
        Assert.True(items[AppTray.LockHeader].IsEnabled);

        items[AppTray.LockHeader].Command!.Press();
        tray.Refresh();
        Assert.False(unlocked);
        Assert.False(items[AppTray.LockHeader].IsEnabled);

        items[AppTray.OpenHeader].Command!.Press();
        Assert.Equal(0, searched);
        Assert.True(items[AppTray.SearchHeader].IsEnabled, "Search… is off while every vault is locked, which it unlocks");
        items[AppTray.SearchHeader].Command!.Press();
        Assert.Equal(1, searched);
        items[AppTray.QuitHeader].Command!.Press();
        Assert.True(open);
        Assert.True(quit);

        Assert.False(tray.IsShown);
        tray.Show(true);
        Assert.True(tray.IsShown);
        Assert.Equal(OperatingSystem.IsMacOS(), MacOSProperties.GetIsTemplateIcon(tray.Icon!));
        tray.Show(false);
        Assert.False(tray.IsShown);
    });

    /// <summary>
    /// Avalonia 12.1.3 and later hand the system only an icon listed in the application's <see cref="TrayIcon.IconsProperty"/>;
    /// one merely made shows nowhere. The real icon needs a real desktop, so this holds the listing that makes it.
    /// </summary>
    [Fact]
    public Task The_icon_is_listed_on_the_application_from_its_first_showing_until_disposed() => HeadlessSession.On(() =>
    {
        var application = Application.Current!;
        var tray = new AppTray(application, () => { }, () => { }, () => { }, () => false, () => { });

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
}
