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
        var canGenerate = true;
        var quit = false;

        using var tray = new AppTray(
            Application.Current!,
            () => open = true,
            () => generated++,
            () => unlocked = false,
            () => unlocked,
            () => canGenerate,
            () => settings++,
            () => quit = true,
            () => AppTray.Status(unlocked ? ["Personal"] : []),
            () => 0);
        var rows = tray.Menu.Items.Select(item => item is NativeMenuItemSeparator ? "-" : ((NativeMenuItem)item).Header!).ToArray();
        var items = tray.Menu.Items.OfType<NativeMenuItem>().Where(item => item is not NativeMenuItemSeparator).ToDictionary(item => item.Header!, StringComparer.Ordinal);

        Assert.Equal(["Personal unlocked", "-", AppTray.OpenHeader, AppTray.GenerateHeader, AppTray.LockHeader, "-", AppTray.SettingsHeader, "-", AppTray.QuitHeader], rows);
        Assert.False(items["Personal unlocked"].IsEnabled, "the status row answers a click");
        Assert.True(items[AppTray.LockHeader].IsEnabled);
        Assert.True(items[AppTray.GenerateHeader].IsEnabled);

        // A vault that can't be changed keeps no value, so none is offered.
        canGenerate = false;
        tray.Refresh();
        Assert.False(items[AppTray.GenerateHeader].IsEnabled);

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
        var tray = new AppTray(application, () => { }, () => { }, () => { }, () => false, () => true, () => { }, () => { }, () => "Locked", () => 0);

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
        using var tray = new AppTray(Application.Current!, () => { }, () => { }, () => { }, () => false, () => true, () => { }, () => { }, () => "Locked", () => 0);
        tray.Show(true);
        var light = tray.Icon!.Icon;

        tray.DarkInk = true;
        var dark = tray.Icon!.Icon;
        Assert.NotSame(light, dark);

        tray.DarkInk = true;
        Assert.Same(dark, tray.Icon!.Icon);
    });

    /// <summary>
    /// While requests wait, the icon carries their number and its tooltip and the menu's first row say it, none naming a vault's item; with
    /// none, all three are as they were. The image changes only with the number, so a menu bar isn't redrawn for every change behind it.
    /// </summary>
    [Fact]
    public Task The_requests_waiting_are_counted_on_the_icon_until_none_waits() => HeadlessSession.On(() =>
    {
        var waiting = 0;
        using var tray = new AppTray(Application.Current!, () => { }, () => { }, () => { }, () => true, () => true, () => { }, () => { }, () => "Personal unlocked", () => waiting);
        tray.Show(true);
        var state = tray.Menu.Items.OfType<NativeMenuItem>().First();
        var plain = tray.Icon!.Icon;
        Assert.Equal(("keypaste", "Personal unlocked"), (tray.Icon.ToolTipText, state.Header));

        waiting = 1;
        tray.Refresh();
        var one = tray.Icon.Icon;
        Assert.NotSame(plain, one);
        Assert.Equal(("keypaste, 1 request waiting", "Personal unlocked · 1 request waiting"), (tray.Icon.ToolTipText, state.Header));
        tray.Refresh();
        Assert.Same(one, tray.Icon.Icon);

        waiting = 12;
        tray.Refresh();
        Assert.Equal(("keypaste, 12 requests waiting", "Personal unlocked · 12 requests waiting"), (tray.Icon.ToolTipText, state.Header));

        waiting = 0;
        tray.Refresh();
        Assert.Equal(("keypaste", "Personal unlocked"), (tray.Icon.ToolTipText, state.Header));
    });

    /// <summary>Requests that came before the icon was first shown are on it from the start.</summary>
    [Fact]
    public Task An_icon_shown_while_requests_wait_carries_their_number() => HeadlessSession.On(() =>
    {
        using var tray = new AppTray(Application.Current!, () => { }, () => { }, () => { }, () => true, () => true, () => { }, () => { }, () => "Personal unlocked", () => 2);
        tray.Show(true);
        Assert.Equal("keypaste, 2 requests waiting", tray.Icon!.ToolTipText);
    });

    /// <summary>The badge is the bundled mark with its corner given to the number: the same drawing in the rest, another drawing for each number, and "9+" past nine.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_badge_leaves_the_mark_as_bundled_and_says_each_number(bool darkInk) => HeadlessSession.On(() =>
    {
        using var asset = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://keypaste-app/Assets/keypaste-tray-{(darkInk ? "dark" : "light")}.png"));
        var bundled = Alpha(asset);
        var drawn = Alpha(new MemoryStream(AppTrayBadge.Png(darkInk, 1, 64)));
        var rest = Enumerable.Range(0, 64 * 64).Where(at => at % 64 < 28 || at / 64 < 28).ToList();
        Assert.Contains(rest, at => bundled[at] == 255);
        // The two renderers differ by under 3/8 of a pixel's ink along an edge; a mark out of place by half a pixel differs by more.
        Assert.All(rest, at => Assert.InRange(Math.Abs(bundled[at] - drawn[at]), 0, 96));

        var numbers = Enumerable.Range(1, 10).Select(count => Convert.ToHexString(AppTrayBadge.Png(darkInk, count, 16))).ToList();
        Assert.Equal(10, numbers.Distinct().Count());
        Assert.Equal(("1", "9", "9+", "9+"), (AppTrayBadge.Text(1), AppTrayBadge.Text(9), AppTrayBadge.Text(10), AppTrayBadge.Text(24)));
    });

    /// <summary>At the smallest size a 3 and an 8 keep their three strokes and the two gaps between them, each a pixel tall, rather than blur into a smudge.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    public Task A_digit_keeps_its_strokes_apart_at_16_pixels(int count) => HeadlessSession.On(() =>
    {
        var drawn = Alpha(new MemoryStream(AppTrayBadge.Png(darkInk: false, count, 16)));
        var middle = Enumerable.Range(9, 7).Select(row => drawn[(row * 16) + 11]).Select(ink => ink > 200 ? "disc" : ink < 128 ? "digit" : "blurred");
        Assert.Equal(["disc", "digit", "disc", "digit", "disc", "digit", "disc"], middle);
    });

    /// <summary>Windows takes an ICO, whose directory names each image's size, length and place.</summary>
    [Fact]
    public void The_ICO_holds_each_image_where_its_directory_says()
    {
        using var made = AppTrayBadge.Ico([(16, [1, 2, 3]), (32, [4, 5])]);
        var ico = made.ToArray();
        Assert.Equal((1, 2), (BitConverter.ToUInt16(ico, 2), BitConverter.ToUInt16(ico, 4)));
        Assert.Equal((16, 32), (ico[6], ico[22]));
        Assert.Equal([1, 2, 3], ico[BitConverter.ToInt32(ico, 18)..][..BitConverter.ToInt32(ico, 14)]);
        Assert.Equal([4, 5], ico[BitConverter.ToInt32(ico, 34)..][..BitConverter.ToInt32(ico, 30)]);
    }

    private static byte[] Alpha(Stream png)
    {
        using var bitmap = Avalonia.Media.Imaging.WriteableBitmap.Decode(png);
        using var pixels = bitmap.Lock();
        var row = new byte[pixels.RowBytes * pixels.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(pixels.Address, row, 0, row.Length);
        return [.. Enumerable.Range(0, pixels.Size.Width * pixels.Size.Height).Select(at => row[(at / pixels.Size.Width * pixels.RowBytes) + (at % pixels.Size.Width * 4) + 3])];
    }

    [Theory]
    [InlineData("keypaste-tray-light.ico")]
    [InlineData("keypaste-tray-dark.ico")]
    [InlineData("keypaste-tray-light.png")]
    [InlineData("keypaste-tray-dark.png")]
    [InlineData("keypaste-menu-bar.png")]
    public Task Each_platform_s_tray_image_is_bundled(string name) => HeadlessSession.On(() =>
        Assert.True(Avalonia.Platform.AssetLoader.Exists(new Uri("avares://keypaste-app/Assets/" + name)), name));
}
