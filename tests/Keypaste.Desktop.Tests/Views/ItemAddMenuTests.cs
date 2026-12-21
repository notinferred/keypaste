using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// The title bar's New is the one add control: it opens a menu of the common kinds and the kinds made last in the vault, then Project…, Folder…,
/// Import… and Generate password (⌥⌘G), naming the vault only while several are unlocked (final 310); ⌘N makes the kind the list shows, else a login.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemAddMenuTests
{
    private static readonly KeyModifiers _command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    [Fact]
    public Task New_opens_its_menu_and_the_chord_makes_the_kind_the_list_shows_else_a_login() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-add-face-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var button = shell.Named<Button>("NewButton");

        Assert.NotNull(button.Flyout);
        Assert.Equal(Strings.NewLabel, Avalonia.Automation.AutomationProperties.GetName(button));
        var newItem = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries.OfType<AppCommand>().Single(command => command.Header == Strings.NewItemLabel);

        shell.Commands.ForChord(newItem.Keys[0].Key, newItem.Keys[0].KeyModifiers)!.Run();
        RenderedShell.Drain();
        Assert.Equal(ItemTemplate.Login, items.NewItem!.Template);
        items.CancelAddCommand.Execute(null);
        RenderedShell.Drain();

        items.ChooseKindCommand.Execute(ItemPlace.ApiKeys);
        RenderedShell.Drain();
        shell.Commands.ForChord(newItem.Keys[0].Key, newItem.Keys[0].KeyModifiers)!.Run();
        RenderedShell.Drain();
        Assert.Equal(ItemTemplate.ApiKey, items.NewItem!.Template);
    });

    [Fact]
    public Task The_menu_lists_the_common_kinds_with_icons_then_the_vaults_other_ways_in_and_names_no_vault_with_one_open() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-add-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        var (menu, _) = shell.OpenMenu("NewButton");
        var rows = menu.Items.OfType<MenuItem>().Where(row => row.IsVisible).ToList();

        // With one vault unlocked the menu names none: the item can go nowhere else.
        var heading = menu.Items.OfType<MenuItem>().Single(row => row.Name == "NewItemHeading");
        Assert.False(heading.IsVisible);
        Assert.Contains("heading", heading.Classes);
        Assert.False(heading.Focusable);
        Assert.Equal(Avalonia.Automation.Peers.AutomationControlType.Text, Avalonia.Automation.AutomationProperties.GetControlTypeOverride(heading));

        string[] rest = [Strings.NewMenuProject, Strings.NewMenuFolder, Strings.NewMenuImport, Strings.GeneratePassword];
        Assert.Equal(["Login", "Password", "Note", "Database", "Card"], TemplateChoice.Common.Select(kind => kind.Label));
        Assert.Equal(TemplateChoice.Common.Select(kind => kind.Label).Concat(rest), rows.Select(row => row.Header));
        Assert.All(rows, row => Assert.IsType<KpIcon>(row.Icon));
        Assert.Equal(rows.Select(row => row.Header), Menus.Rows(menu).Where(row => row.IsVisible).Select(row => row.Header));

        // In All items ⌘N makes a login, so the login's row carries it; Generate password carries ⌥⌘G, as the app's command does.
        var kinds = rows.SkipLast(rest.Length).ToList();
        Assert.Equal(new KeyGesture(Key.N, _command), kinds[0].InputGesture);
        Assert.All(kinds.Skip(1), row => Assert.Null(row.InputGesture));
        Assert.Equal(OperatingSystem.IsMacOS() ? new KeyGesture(Key.G, _command | KeyModifiers.Alt) : null, rows[^1].InputGesture);
        var file = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries;
        Assert.Equal(rows[^1].InputGesture, file.OfType<AppCommand>().Single(command => command.Header == AppCommands.GenerateHeader).Keys is [var generate, ..] ? generate : null);

        // The other templates stay a click away, in File's New item by kind.
        Menus.Choose(menu, rows[1]);
        Assert.Equal(ItemTemplate.Password, items.NewItem!.Template);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task The_menu_offers_the_kinds_made_last_in_the_vault_after_the_common_ones_and_remembers_them() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-add-recent-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        foreach (var (kind, title) in new[] { (ItemTemplate.SshKey, "deploy"), (ItemTemplate.Wifi, "home"), (ItemTemplate.Login, "site") })
        {
            items.BeginAddOfKindCommand.Press(kind);
            items.NewItem!.Title = title;
            items.ConfirmAddCommand.Press();
            RenderedShell.Drain();
        }

        var (menu, _) = shell.OpenMenu("NewButton");
        var rows = menu.Items.OfType<MenuItem>().Where(row => row.IsVisible).ToList();

        string[] expected = [.. TemplateChoice.Common.Select(kind => kind.Label), TemplateChoice.Of(ItemTemplate.Wifi).Label, TemplateChoice.Of(ItemTemplate.SshKey).Label, Strings.NewMenuProject, Strings.NewMenuFolder, Strings.NewMenuImport, Strings.GeneratePassword];
        Assert.Equal(expected, rows.Select(row => row.Header));
        Assert.Equal(expected, Menus.Rows(menu).Where(row => row.IsVisible && !row.Classes.Contains("heading")).Select(row => row.Header));
        Assert.Equal(["Login", "Wifi", "SshKey"], shell.Shell.Preferences.Current.KindsUsedIn(shell.Session.VaultPath!).Take(3));

        Menus.Choose(menu, rows[5]);
        Assert.Equal(ItemTemplate.Wifi, items.NewItem!.Template);
    });

    // Each title bar on every system, since New sits at its left on Windows and Linux and at its right on macOS.
    [Theory]
    [InlineData(100, "Windows")]
    [InlineData(200, "Windows")]
    [InlineData(100, "Linux")]
    [InlineData(200, "Linux")]
    [InlineData(100, "MacOS")]
    [InlineData(200, "MacOS")]
    public Task The_menu_opens_4px_under_New_aligned_to_it_with_a_shadow(int percent, string drawnAs) => HeadlessSession.On(() =>
    {
        var was = WindowChrome.System;
        WindowChrome.System = Enum.Parse<TitleBarSystem>(drawnAs);
        InterfaceZoom.Set(percent);

        try
        {
            using var shell = new RenderedShell("keypaste-item-add-place-");
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            var button = shell.Named<Button>("NewButton");

            var (menu, _) = shell.OpenMenu("NewButton");
            var chrome = Chrome(menu);

            // Under New, its left edge under New's on Windows and Linux, and its right edge under New's on macOS, where New sits at the bar's right.
            var under = button.PointToScreen(new Point(WindowChrome.ActionsAtEnd ? button.Bounds.Width : 0, button.Bounds.Height));
            var top = chrome.PointToScreen(new Point(WindowChrome.ActionsAtEnd ? chrome.Bounds.Width : 0, 0));

            Assert.InRange(top.X, under.X - 1, under.X + 1);
            Assert.InRange(top.Y - under.Y, (4 * percent / 100) - 1, (4 * percent / 100) + 1);
            Assert.NotEqual(default, chrome.BoxShadow);

            // The shadow draws whole: the menu keeps room for its blur and offset on every side.
            var room = Menus.Presenter(menu).Margin;
            foreach (var shadow in chrome.BoxShadow)
            {
                var reach = shadow.Blur + shadow.Spread;
                Assert.True(room.Left >= reach - shadow.OffsetX && room.Right >= reach + shadow.OffsetX, $"{shadow} is cut at the sides by {room}");
                Assert.True(room.Top >= reach - shadow.OffsetY && room.Bottom >= reach + shadow.OffsetY, $"{shadow} is cut at the top or bottom by {room}");
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
            WindowChrome.System = was;
        }
    });

    /// <summary>
    /// The entrance fades in and grows from 0.97 in 150 ms on cubic-bezier(0,0,0,1) from the menu's top-left, and the exit fades out in 100 ms on
    /// cubic-bezier(0.3,0,1,1); with Reduce motion only the fades run. Checked as declared and at their ends, since a runner's clock decides what any
    /// moment between shows.
    /// </summary>
    [Fact]
    public Task The_menu_fades_and_grows_in_from_its_button_and_fades_out() => HeadlessSession.On(() =>
    {
        AssertMotion(MenuMotion.Entrance(reduced: false), 150, (0, 0, 0, 1), [(0d, 0d, 0.97), (1d, 1d, 1d)]);
        AssertMotion(MenuMotion.Entrance(reduced: true), 150, (0, 0, 0, 1), [(0d, 0d, null), (1d, 1d, null)]);
        AssertMotion(MenuMotion.Exit(), 100, (0.3, 0, 1, 1), [(0d, 1d, null), (1d, 0d, null)]);

        using var motion = new DrivenMenuMotion(reduced: false);
        using var shell = new RenderedShell("keypaste-item-add-motion-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        var (menu, _) = shell.OpenMenu("NewButton");
        var presenter = Menus.Presenter(menu);
        Assert.Equal(RelativePoint.TopLeft, presenter.RenderTransformOrigin);

        motion.Advance(TimeSpan.Zero);
        Assert.Equal(0, presenter.Opacity);
        Assert.Equal(0.97, presenter.RenderTransform!.Value.M11, 3);

        motion.Advance(MenuMotion.Entering / 2);
        Assert.InRange(presenter.Opacity, 0.01, 0.99);
        Assert.InRange(presenter.RenderTransform!.Value.M11, 0.9701, 0.9999);

        motion.Advance(MenuMotion.Entering / 2);
        Assert.Equal(1, presenter.Opacity);
        Assert.Equal(1, presenter.RenderTransform!.Value.M11);

        menu.Hide();
        RenderedShell.Drain();
        Assert.True(menu.IsOpen, "the menu closed before fading out");

        motion.Advance(MenuMotion.Leaving / 2);
        Assert.True(menu.IsOpen, "the menu closed before its fade ended");
        Assert.InRange(presenter.Opacity, 0.01, 0.99);

        motion.Advance(MenuMotion.Leaving / 2);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task With_reduce_motion_the_menu_only_fades() => HeadlessSession.On(() =>
    {
        using var motion = new DrivenMenuMotion(reduced: true);
        using var shell = new RenderedShell("keypaste-item-add-reduced-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        var (menu, _) = shell.OpenMenu("NewButton");
        var presenter = Menus.Presenter(menu);
        Assert.Null(presenter.RenderTransform);

        motion.Advance(TimeSpan.Zero);
        Assert.Equal(0, presenter.Opacity);
        motion.Advance(MenuMotion.Entering);
        Assert.Equal(1, presenter.Opacity);
        Assert.Null(presenter.RenderTransform);

        menu.Hide();
        motion.Advance(MenuMotion.Leaving);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_closing_menu_takes_no_keys_and_Escape_gives_the_keyboard_back_to_its_button() => HeadlessSession.On(() =>
    {
        using var motion = new DrivenMenuMotion(reduced: false);
        using var shell = new RenderedShell("keypaste-item-add-escape-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        // As a person opens it from the keyboard: the arrow holds the keyboard as its menu opens.
        shell.Named<Button>("NewButton").Focus(NavigationMethod.Tab);
        var (menu, drawn) = shell.OpenMenu("NewButton");
        motion.Advance(MenuMotion.Entering);

        drawn.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        drawn.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.True(menu.IsOpen, "Escape closed the menu without its fade");

        // Return while it fades, which the clock holds still until the test moves it.
        drawn.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        drawn.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.False(items.IsAdding, "Enter chose a row of a closing menu");

        motion.Advance(MenuMotion.Leaving);
        Assert.False(menu.IsOpen);
        Assert.False(items.IsAdding, "Enter chose a row of a closing menu");
        Assert.Same(shell.Named<Button>("NewButton"), shell.Window.FocusManager?.GetFocusedElement());
    });

    [Fact]
    public Task Choosing_a_kind_with_the_keyboard_gives_the_keyboard_to_its_form() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-add-enter-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        var (menu, drawn) = shell.OpenMenu("NewButton");
        Menus.WaitOutTheEntrance();
        drawn.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        drawn.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Menus.WaitOutTheExit(menu);
        RenderedShell.Drain();

        Assert.Equal(ItemTemplate.Login, items.NewItem?.Template);
        var focused = shell.Window.FocusManager?.GetFocusedElement();
        Assert.True(ReferenceEquals(shell.Named<TextBox>("NewItemTitle"), focused), $"the keyboard went to {(focused as Avalonia.Controls.Control)?.Name ?? focused?.ToString()}, not the title");
    });

    [Theory]
    [InlineData("NewButton", 1)]
    [InlineData("SortMenu", 2)]
    public Task A_menu_heading_is_a_dim_label(string button, int count) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-label-", secondVault: "acme");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        var (menu, _) = shell.OpenMenu(button);
        var labels = Menus.Presenter(menu).GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("section-heading")).ToList();
        Assert.Equal(count, labels.Count);
        Assert.True(shell.Window.TryFindResource("KpDim", shell.Window.ActualThemeVariant, out var token));
        Assert.All(labels, label =>
        {
            Assert.False(string.IsNullOrWhiteSpace(label.Text));
            Assert.Equal(11.5, label.FontSize);
            Assert.Equal(FontWeight.Normal, label.FontWeight);
            Assert.Equal(((ISolidColorBrush)token!).Color, ((ISolidColorBrush)label.Foreground!).Color);
        });
    });

    /// <summary>A menu divider sits equally inside both edges of the pointed row's fill.</summary>
    [Theory]
    [InlineData("NewButton")]
    [InlineData("ProjectMore")]
    public Task The_menu_divider_is_inset_from_both_ends_of_the_rows(string button) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-insets-");
        if (button == "ProjectMore")
        {
            shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        }
        else
        {
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
        }

        var (menu, _) = shell.OpenMenu(button);
        var presenter = Menus.Presenter(menu);
        var fill = Menus.Rows(menu).First(row => row.Focusable).GetVisualDescendants().OfType<Border>().First(border => border.Name == "PART_LayoutRoot");
        var separator = presenter.GetVisualDescendants().OfType<Separator>().First(line => line.IsVisible);
        var fillLeft = fill.TranslatePoint(default, presenter)!.Value.X;
        var separatorLeft = separator.TranslatePoint(default, presenter)!.Value.X;

        Assert.Equal(new Thickness(4, 5), separator.Margin);
        Assert.Equal(1, separator.Bounds.Height);
        Assert.Equal(fillLeft + 4, separatorLeft, 1);
        Assert.Equal(fillLeft + fill.Bounds.Width - 4, separatorLeft + separator.Bounds.Width, 1);
        Assert.True(shell.Window.TryFindResource("KpRadiusSmall", out var radius));
        Assert.Equal(radius, fill.CornerRadius);
    });

    [Fact]
    public Task In_a_place_of_one_kind_the_chord_and_the_menus_mark_name_its_kind() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-add-chord-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Place = ItemPlace.ApiKeys;
        RenderedShell.Drain();

        var (menu, _) = shell.OpenMenu("NewButton");
        var marked = menu.Items.OfType<MenuItem>().Where(row => row.InputGesture == new KeyGesture(Key.N, _command)).ToList();
        Assert.Equal(ItemTemplate.ApiKey, Assert.Single(marked).CommandParameter);
        menu.Hide();
        Menus.WaitOutTheExit(menu);

        var newItem = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries.OfType<AppCommand>().Single(command => command.Header == Strings.NewItemLabel);
        shell.Commands.ForChord(newItem.Keys[0].Key, newItem.Keys[0].KeyModifiers)!.Run();
        Assert.Equal(ItemTemplate.ApiKey, items.NewItem!.Template);
        Assert.Same(items.NewItem.Places[0], items.NewItem.SaveIn);
    });

    [Fact]
    public Task Choosing_each_common_template_opens_its_form() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-add-kind-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        foreach (var kind in TemplateChoice.Common)
        {
            var (menu, _) = shell.OpenMenu("NewButton");
            Menus.Choose(menu, menu.Items.OfType<MenuItem>().First(entry => Equals(entry.CommandParameter, kind.Template)));

            // An environment is a project's stage: Environment… names a new project, not an item no project holds.
            if (kind.Template == ItemTemplate.Project)
            {
                Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).IsAdding);
                Assert.False(menu.IsOpen);
                items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
                continue;
            }

            Assert.True(items.IsAdding);
            Assert.Equal(kind.Template, items.NewItem!.Template);
            Assert.True(shell.Named<Border>("NewItemDialog").IsEffectivelyVisible);
            Assert.False(menu.IsOpen);

            items.CancelAddCommand.Execute(null);
            RenderedShell.Drain();
        }
    });

    [Fact]
    public Task The_file_menu_reaches_every_template_and_change_kind_every_kind_kept() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-add-menu-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var file = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries;
        var kinds = file.OfType<AppSubmenu>().Single(submenu => submenu.Header == Strings.NewItemByKind).Entries().OfType<AppCommand>().ToList();

        Assert.Equal(TemplateChoice.All.Select(kind => kind.MenuLabel), kinds.Select(command => command.Header));
        Assert.DoesNotContain(TemplateChoice.Kept, kind => kind.Template == ItemTemplate.Blank);

        foreach (var (command, kind) in kinds.Zip(TemplateChoice.All))
        {
            command.Run();
            RenderedShell.Drain();

            if (kind.Template == ItemTemplate.Project)
            {
                Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).IsAdding);
                items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
                continue;
            }

            Assert.Equal(kind.Template, items.NewItem!.Template);
            items.CancelAddCommand.Execute(null);
        }
    });

    private static void AssertMotion(Motion motion, int milliseconds, (double, double, double, double) curve, (double Cue, double Opacity, double? Scale)[] frames)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), motion.Duration);
        Assert.Equal(curve, (motion.Easing.X1, motion.Easing.Y1, motion.Easing.X2, motion.Easing.Y2));
        Assert.Equal((frames[0].Opacity, frames[0].Scale ?? 1), (motion.FromOpacity, motion.FromScale));
        Assert.Equal((frames[^1].Opacity, frames[^1].Scale ?? 1), (motion.ToOpacity, motion.ToScale));
    }

    // The menu's drawn surface: the border its presenter draws, inside the room it keeps for its shadow.
    private static Border Chrome(MenuFlyout menu) => Menus.Presenter(menu).GetVisualDescendants().OfType<Border>().First();
}
