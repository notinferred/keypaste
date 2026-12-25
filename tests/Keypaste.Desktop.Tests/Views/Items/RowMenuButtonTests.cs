using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// The ⋯ at the end of an open item's field and attachment rows: it shows under the pointer or the keyboard, opens the menu a right-click on the row
/// opens, moves nothing, and its name never says the value.
/// </summary>
[Trait("Level", "UI")]
public sealed class RowMenuButtonTests
{
    private static readonly EntryName _box = new(string.Empty, "box");

    private static readonly string _long = string.Concat(Enumerable.Repeat("north-wind-", 60));

    private static readonly string _key = MadeKey();

    // One field of each kind that has a menu, by its row's label.
    private static readonly string[] _labels =
        ["Username", "Password", "Website", "One-time code", "Notes", "Region", "Long", "LONG_SECRET", "Runbook", "Active", "Renews", "Second code", "Private key", "Certificate", "Token", "Passkey", "notes.txt"];

    private static string MadeKey()
    {
        using var made = System.Security.Cryptography.ECDsa.Create();
        return made.ExportPkcs8PrivateKeyPem();
    }

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "other", Password = "another" });
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", Password = RenderedShell.Current, Url = "https://box.example", Notes = "Rotate in June.\nThen tell the team." });
        Assert.True(vault.SetTotp(_box, "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
        Assert.True(vault.SetFields(
            _box,
            [
                new FieldWrite("Region", "eu-west", Protect: false, Type: FieldType.Text),
                new FieldWrite("Long", _long, Protect: false, Type: FieldType.Text),
                new FieldWrite("LONG_SECRET", new string('y', 300)),
                new FieldWrite("Runbook", "Restart it.\nThen look.", Protect: false, Type: FieldType.Note),
                new FieldWrite("Active", "true", Type: FieldType.Checkbox),
                new FieldWrite("Renews", "2027-03-02", Type: FieldType.Date),
                new FieldWrite("Second code", "JBSWY3DPEHPK3PXP", Type: FieldType.OneTimeCode),
                new FieldWrite("Private key", _key, Type: FieldType.PrivateKey),
                new FieldWrite("Certificate", FieldScreensExport.DemoCertificate("box.example", DateTimeOffset.UtcNow.AddDays(90), "box.example"), Type: FieldType.Certificate),
                new FieldWrite("Token", FieldReferences.To(new EntryName(string.Empty, "other") { Uuid = vault.EntryUuid(new EntryName(string.Empty, "other")) }, "password"), Type: FieldType.Reference),
            ]));
        vault.SetFieldsUnchecked(_box, [new FieldWrite("KPEX_PASSKEY_USERNAME", "ops", Protect: false), new FieldWrite("KPEX_PASSKEY_PRIVATE_KEY_PEM", "demo-passkey", Protect: true)]);
        using var note = new MemoryStream("a note"u8.ToArray());
        Assert.True(vault.AddAttachment(_box, "notes.txt", note, out _));
        vault.AddEntry(new VaultEntry { Title = "bare", Kind = ItemKind.Login });
    }

    private static EntriesViewModel Open(RenderedShell shell, string title = "box")
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == title);
        shell.Settle();
        return entries;
    }

    private static List<FieldRow> Rows(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible && row.Classes.Contains("item-field") && row.DataContext is ItemField or EntryAttachmentRow && AppCommands.HasContextMenu(row.DataContext))];

    private static FieldRow Row(RenderedShell shell, string label)
    {
        var row = Assert.Single(Rows(shell), row => row.Label == label);
        row.BringIntoView();
        shell.Settle();
        return row;
    }

    private static RowMenuButton More(FieldRow row) =>
        Assert.Single(row.GetVisualDescendants().OfType<RowMenuButton>(), button => button.IsEffectivelyVisible);

    private static MenuFlyout? OpenMenu(FieldRow row) =>
        row.GetSelfAndVisualDescendants().Concat(row.GetVisualAncestors()).OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>().SingleOrDefault(menu => menu.IsOpen);

    private static MenuFlyout Opened(FieldRow row)
    {
        var menu = OpenMenu(row);
        Assert.NotNull(menu);
        return menu;
    }

    private static List<string> Headers(MenuFlyout menu) => [.. menu.Items.Select(item => item is MenuItem { Header: string header } ? header : "-")];

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }

    private static void RightClick(RenderedShell shell, FieldRow row)
    {
        var at = row.TranslatePoint(new Point(20, 14), shell.Window)!.Value;
        shell.Window.MouseDown(at, MouseButton.Right);
        shell.Window.MouseUp(at, MouseButton.Right);
        RenderedShell.Drain();
    }

    private static void Hold(RenderedShell shell, PhysicalKey key)
    {
        for (var press = 0; press < 5; press++)
        {
            shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }

    // A pressed button is drawn a little smaller and grows back over a few frames.
    private static void Rest(RowMenuButton more)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                return more.RenderTransform?.Value.IsIdentity != false;
            },
            TimeSpan.FromSeconds(30),
            "the pressed button never came to rest");
    }

    private static HoverActions Slot(RowMenuButton more) => more.FindAncestorOfType<HoverActions>()!;

    private static Rect Place(Control part, Visual window) => new(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);

    /// <summary>Every row with a menu has the one ⋯, named for its row, and it opens what a right-click there opens.</summary>
    [Fact]
    public Task The_button_opens_the_menu_a_right_click_opens_on_every_row_that_has_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-", Seed);
        Open(shell);
        Assert.Equal(_labels.Order(), Rows(shell).Select(row => row.Label!).Order());

        foreach (var label in _labels)
        {
            var row = Row(shell, label);
            RightClick(shell, row);
            var menu = Opened(row);
            var offered = Headers(menu);
            menu.Hide();
            RenderedShell.Drain();

            var more = More(row);
            Assert.Equal($"More for {label}", AutomationProperties.GetName(more));
            Assert.Equal($"More for {label}", ToolTip.GetTip(more));
            shell.Hover(row);
            WindowInput.Tap(shell.Window, more);
            menu = Opened(row);
            Assert.Equal(offered, Headers(menu));
            menu.Hide();
            RenderedShell.Drain();
        }

        foreach (var secret in new[] { RenderedShell.Current, new string('y', 300), _key.Split('\n')[1] })
        {
            AutomationSurface.AssertNothingExposes(shell.Window, secret);
        }
    });

    /// <summary>It is out of sight until the pointer or the keyboard is on its row, and coming, being pressed and going move nothing in the row or under it.</summary>
    [Theory]
    [InlineData(1280, 100)]
    [InlineData(720, 100)]
    [InlineData(1280, 200)]
    public Task It_shows_on_its_row_alone_and_moves_nothing(double width, int zoom) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-still-", Seed);
        shell.Window.Width = width;
        InterfaceZoom.Set(zoom);
        Open(shell);

        foreach (var label in _labels)
        {
            var row = Row(shell, label);
            WindowInput.Leave(shell.Window);
            shell.Window.FocusManager!.Focus(null);
            shell.Settle();
            var more = More(row);
            var slot = Slot(more);
            Assert.Equal(0, slot.Opacity);
            var under = Rows(shell).Where(other => other != row).ToList();
            var still = Still();
            Assert.True(new Rect(shell.Window.Bounds.Size).Contains(Place(more, shell.Window)), $"{label}'s button is at {Place(more, shell.Window)}");

            shell.Hover(row);
            shell.Frame();
            Assert.Equal(1, slot.Opacity);
            Assert.Equal(still, Still());
            Assert.All(Rows(shell).Where(other => other != row), other => Assert.True(Slot(More(other)).Opacity == 0, $"{other.Label}'s buttons show while the pointer is on {label}"));

            WindowInput.Tap(shell.Window, more);
            Rest(more);
            shell.Frame();
            Assert.Equal(still, Still());
            Opened(row).Hide();
            WindowInput.Leave(shell.Window);
            shell.Settle();

            Assert.True(more.Focus(NavigationMethod.Tab));
            shell.Settle();
            Assert.Equal(1, slot.Opacity);
            Assert.Equal(still, Still());

            // The row's own height, the button, and every row around it.
            List<Rect> Still() => [Place(row, shell.Window), Place(more, shell.Window), .. under.Select(other => Place(other, shell.Window))];
        }
    });

    /// <summary>It stands last: after Reveal and Copy, 4 from the button before it.</summary>
    [Fact]
    public Task It_stands_after_the_rows_other_buttons() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-last-", Seed);
        Open(shell);

        foreach (var label in new[] { "Password", "Region", "Long", "LONG_SECRET", "Runbook", "Token" })
        {
            var row = Row(shell, label);
            shell.Hover(row);
            shell.Frame();
            var more = Place(More(row), shell.Window);
            var before = Slot(More(row)).GetVisualDescendants().OfType<Button>().Last(button => button.IsEffectivelyVisible && button is not RowMenuButton);
            Assert.Equal(Place(before, shell.Window).Right + 4, more.X, 0.5);
            Assert.Equal((26, 26), (more.Width, more.Height));
        }
    });

    /// <summary>
    /// Tab reaches it from its row, Return and Space open its menu, and Escape gives it the keyboard back, so a second press opens the menu again.
    /// </summary>
    [Theory]
    [InlineData("LONG_SECRET", PhysicalKey.Enter)]
    [InlineData("Region", PhysicalKey.Space)]
    [InlineData("One-time code", PhysicalKey.Enter)]
    [InlineData("Active", PhysicalKey.Space)]
    [InlineData("notes.txt", PhysicalKey.Enter)]
    public Task The_keyboard_reaches_it_and_comes_back_to_it(string label, PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-keys-", Seed);
        Open(shell);
        var row = Row(shell, label);
        var more = More(row);
        TabTo(shell, row, more);
        Assert.Contains(":focus-visible", more.Classes);
        Assert.Equal(1, Slot(more).Opacity);

        for (var time = 0; time < 2; time++)
        {
            Press(shell, key);
            var menu = Opened(row);
            Assert.Equal(label == "notes.txt" ? "Save attachment…" : label, Headers(menu)[0]);
            Assert.Contains(":menu-open", more.Classes);
            Press(shell, PhysicalKey.Escape);
            Assert.False(menu.IsOpen);
            Assert.True(more.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
            Assert.Contains(":focus-visible", more.Classes);
            Assert.DoesNotContain(":menu-open", more.Classes);
        }

        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    /// <summary>A key held on it opens the menu and chooses nothing in it; one held on a menu's row chooses once and doesn't open the menu again.</summary>
    [Theory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.Space)]
    public Task A_held_key_does_one_thing(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-held-", Seed);
        Open(shell);
        var row = Row(shell, "LONG_SECRET");
        var more = More(row);
        Assert.True(more.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();

        Hold(shell, key);
        var menu = Opened(row);
        Assert.Equal(0, shell.Clipboard.SetCount);

        var copy = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == "Copy name");
        for (var step = 0; !copy.IsSelected; step++)
        {
            Assert.True(step < menu.Items.Count, "the arrows never reach Copy name");
            Press(shell, PhysicalKey.ArrowDown);
        }

        // Space chooses nothing in a menu.
        Hold(shell, PhysicalKey.Enter);
        Assert.False(menu.IsOpen);
        Assert.Null(OpenMenu(row));
        Assert.Equal((1, "LONG_SECRET"), (shell.Clipboard.SetCount, shell.Clipboard.Content));
    });

    /// <summary>Escape held on the menu closes it and nothing behind it, however the menu was opened and whether or not the row has keys of its own.</summary>
    [Theory]
    [InlineData("Region", "keyboard")]
    [InlineData("Region", "click")]
    [InlineData("notes.txt", "keyboard")]
    [InlineData("notes.txt", "click")]
    [InlineData("notes.txt", "right-click")]
    public Task Escape_held_on_the_menu_closes_the_menu_alone(string label, string by) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-escape-", Seed);
        var entries = Open(shell);
        shell.Shell.SearchBar.Text = "box";
        shell.Settle();
        var row = Row(shell, label);

        if (by == "keyboard")
        {
            Assert.True(More(row).Focus(NavigationMethod.Tab));
            Press(shell, PhysicalKey.Enter);
        }
        else if (by == "click")
        {
            shell.Hover(row);
            WindowInput.Tap(shell.Window, More(row));
        }
        else
        {
            RightClick(shell, row);
        }

        var menu = Opened(row);

        Hold(shell, PhysicalKey.Escape);
        Assert.False(menu.IsOpen);
        Assert.Equal("box", shell.Shell.SearchBar.Text);
        Assert.Equal("box", entries.Selected?.Title);
        Assert.True(by == "keyboard" ? More(row).IsFocused : row.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
    });

    /// <summary>The ring round the row whose menu is open reaches past the row at both sides, and nothing round it cuts it off.</summary>
    [Theory]
    [InlineData("Region", 100)]
    [InlineData("notes.txt", 100)]
    [InlineData("notes.txt", 200)]
    public Task The_ring_round_an_open_menus_row_is_whole(string label, int zoom) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-ring-", Seed);
        InterfaceZoom.Set(zoom);
        Open(shell);
        var row = Row(shell, label);
        shell.Hover(row);
        WindowInput.Tap(shell.Window, More(row));
        Opened(row);
        shell.Settle();

        var fill = row.GetVisualDescendants().OfType<Border>().First(part => part.Name == "Fill");
        Assert.True(fill.BoxShadow.Count > 0, "the row has no ring");
        var (left, right) = Edges(fill);
        Assert.True(left < Edges(row).Left && right > Edges(row).Right, "the ring is no wider than the row");
        Assert.All(fill.GetVisualAncestors().OfType<Control>().Where(part => part.ClipToBounds), part =>
            Assert.True(Edges(part).Left <= left && Edges(part).Right >= right, $"{part.GetType().Name} {part.Name} at {Edges(part)} cuts the ring at {(left, right)}"));

        (double Left, double Right) Edges(Control part) =>
            (part.TranslatePoint(default, shell.Window)!.Value.X, part.TranslatePoint(new Point(part.Bounds.Width, 0), shell.Window)!.Value.X);
    });

    /// <summary>A click gives the row the keyboard as a right-click does, and a second click closes the menu.</summary>
    [Fact]
    public Task A_click_opens_it_and_a_second_click_closes_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-click-", Seed);
        Open(shell);
        var row = Row(shell, "Region");
        shell.Hover(row);
        WindowInput.Tap(shell.Window, More(row));
        var menu = Opened(row);
        Rest(More(row));
        var under = Place(More(row), shell.Window);
        var box = menu.Items.OfType<MenuItem>().First().FindAncestorOfType<MenuFlyoutPresenter>()!;
        var top = box.PointToScreen(default).Y - shell.Window.PointToScreen(default).Y;
        Assert.True(Math.Abs(top - under.Bottom - 4) <= 1 || Math.Abs(under.Y - top - box.Bounds.Height - 4) <= 1, $"the menu at {top}, {box.Bounds.Height} high, is not 4 from its button at {under}");

        WindowInput.Tap(shell.Window, More(row));
        Assert.False(menu.IsOpen);
        Assert.Null(OpenMenu(row));
        Assert.True(row.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
    });

    /// <summary>A shown value hides as the menu opens, since the menu may cover the button that hides it.</summary>
    [Fact]
    public Task It_hides_a_shown_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-shown-", Seed);
        Open(shell);
        var row = Row(shell, "Password");
        var cell = row.GetVisualDescendants().OfType<CopyableValue>().First(value => value.IsEffectivelyVisible);
        cell.RevealToggle.Toggle();
        var hidden = row.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.IsEffectivelyVisible);
        Assert.True(hidden.IsRevealed);

        shell.Hover(row);
        WindowInput.Tap(shell.Window, More(row));
        Assert.False(hidden.IsRevealed);
        Opened(row).Hide();
    });

    /// <summary>In a vault that can't be changed the menu holds only what still runs.</summary>
    [Fact]
    public Task A_read_only_vaults_menu_leaves_out_what_cant_run() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-read-only-", Seed);
        var detail = Open(shell).Detail!;
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        shell.Session.Changes.Look();
        shell.Settle();
        Assert.True(detail.IsReadOnlyVault);

        foreach (var (label, offered) in new[] { ("LONG_SECRET", new[] { "LONG_SECRET", "Copy", "Reveal", "Copy name", "-", "Type and rules…" }), ("Region", ["Region", "Copy", "Copy name", "-", "Type and rules…"]), ("Active", ["Active", "Copy name", "-", "Type and rules…"]) })
        {
            var row = Row(shell, label);
            shell.Hover(row);
            WindowInput.Tap(shell.Window, More(row));
            var menu = Opened(row);
            Assert.Equal(offered, Headers(menu));
            menu.Hide();
            RenderedShell.Drain();
        }
    });

    /// <summary>Edit has its own buttons in each row, and a row with no value has no menu, so neither shows it.</summary>
    [Fact]
    public Task Edit_and_an_empty_row_have_none() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-more-none-", Seed);
        Open(shell, "bare");
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<RowMenuButton>(), button => button.IsEffectivelyVisible);

        var detail = Open(shell).Detail!;
        detail.EditCommand.Execute(null);
        shell.Settle();
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<RowMenuButton>(), button => button.IsEffectivelyVisible);
    });

    private static void TabTo(RenderedShell shell, FieldRow row, RowMenuButton more)
    {
        Assert.True(row.Focus(NavigationMethod.Tab));

        for (var step = 0; !more.IsFocused; step++)
        {
            Assert.True(step < 6, $"Tab never reached the button, the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
            Press(shell, PhysicalKey.Tab);
        }
    }
}
