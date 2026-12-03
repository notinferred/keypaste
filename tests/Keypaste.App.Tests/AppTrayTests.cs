using Avalonia.Controls;
using Xunit;

namespace Keypaste.App.Tests;

/// <summary>The tray menu's Open, Search…, Lock and Quit, Lock offered only while it can act, and a template image in the macOS menu bar.</summary>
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

        using var tray = new AppTray(() => open = true, () => searched++, () => unlocked = false, () => unlocked, () => quit = true);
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
}
