using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// The menu of an open item's field: headed by the field's name, holding what its row can do with the keys that do it there. It shows and copies as the
/// row's own buttons do, and never holds the value.
/// </summary>
[Trait("Level", "UI")]
public sealed class FieldMenuTests
{
    private const string _codeSetup = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private static readonly KeyModifiers _shown = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private static void Seed(Vault vault)
    {
        var box = new EntryName(string.Empty, "box");
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", Password = RenderedShell.Current, Url = "https://box.example", Notes = "Rotate in June." });
        Assert.True(vault.SetTotp(box, _codeSetup));
        vault.SetFields(box, [new FieldWrite("RESEND_API_KEY", RenderedShell.FieldValue), new FieldWrite("Region", "eu-west", Protect: false, Type: FieldType.Text), new FieldWrite("Active", "true", Type: FieldType.Checkbox)]);
        vault.AddEntry(new VaultEntry { Title = "bare", Kind = ItemKind.Login });
    }

    private static EntriesViewModel Open(RenderedShell shell, string title = "box")
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == title);
        shell.Settle();
        return entries;
    }

    private static FieldRow Row(RenderedShell shell, string label)
    {
        var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.IsEffectivelyVisible && row.Label == label && row.DataContext is ItemField);
        row.BringIntoView();
        shell.Settle();
        return row;
    }

    private static MenuFlyout RightClick(RenderedShell shell, FieldRow row)
    {
        var at = row.TranslatePoint(new Point(20, 14), shell.Window)!.Value;
        shell.Window.MouseDown(at, MouseButton.Right);
        shell.Window.MouseUp(at, MouseButton.Right);
        RenderedShell.Drain();
        return Opened(row);
    }

    private static MenuFlyout Opened(FieldRow row) =>
        Assert.Single(row.GetSelfAndVisualDescendants().Concat(row.GetVisualAncestors()).OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>(), menu => menu.IsOpen);

    private static void Choose(MenuFlyout menu, string header)
    {
        menu.Items.OfType<MenuItem>().Single(item => item.Header as string == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        RenderedShell.Drain();
    }

    private static IEnumerable<string> Headers(MenuFlyout menu) => menu.Items.Select(item => item is MenuItem { Header: string header } ? header : "-");

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    // Holds Return a little, as a person does, so its repeats reach the card.
    private static void OpenRulesWithKeys(RenderedShell shell, FieldRow row)
    {
        Assert.True(row.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.F10, RawInputModifiers.Shift);
        var menu = Opened(row);
        var item = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == Strings.TypeAndRulesMenu);
        for (var step = 0; !item.IsSelected; step++)
        {
            Assert.True(step < menu.Items.Count, "the arrows never reach Type and rules");
            Press(shell, PhysicalKey.ArrowDown);
        }

        for (var press = 0; press < 5; press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
    }

    private static RevealedValue Hidden(FieldRow row) => row.GetVisualDescendants().OfType<RevealedValue>().Single(cell => cell.IsEffectivelyVisible);

    private static void Copied(RenderedShell shell, int before) =>
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > before; }, TimeSpan.FromSeconds(10), "nothing was copied");

    /// <summary>Only what a row can do is listed, so no menu holds a row that is off, and a field with nothing more ends without a line.</summary>
    [Theory]
    [InlineData("RESEND_API_KEY", "Copy", "Reveal", "Edit", "Copy name", "-", "Generate value…", "Type and rules…", "Delete field")]
    [InlineData("Region", "Copy", "Edit", "Copy name", "-", "Type and rules…", "Delete field")]
    [InlineData("Active", "Edit", "Copy name", "-", "Type and rules…", "Delete field")]
    [InlineData("Username", "Copy", "Edit", "Copy name", "-", "Delete field")]
    [InlineData("Password", "Copy", "Reveal", "Edit", "Copy name")]
    [InlineData("Website", "Copy", "Edit", "Copy name", "-", "Delete field")]
    [InlineData("One-time code", "Copy", "Edit", "Copy name")]
    [InlineData("Notes", "Copy", "Edit", "Copy name", "-", "Type and rules…", "Delete field")]
    public Task A_right_click_on_a_field_opens_that_fields_menu_under_its_name(string field, params string[] offered) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-", Seed);
        Open(shell);

        var menu = RightClick(shell, Row(shell, field));

        Assert.Equal([field, .. offered], Headers(menu));
        var rows = menu.Items.OfType<MenuItem>().ToList();
        Assert.False(rows[0].Focusable);
        Assert.All(rows.Skip(1), row => Assert.True(row.IsEffectivelyEnabled, $"{row.Header} is off"));
        Assert.Equal(
            new[] { ("Copy", new KeyGesture(Key.Enter)), ("Reveal", new KeyGesture(Key.R, _shown)), ("Edit", new KeyGesture(Key.E, _shown)) }.Where(key => offered.Contains(key.Item1)),
            rows.Where(row => row.InputGesture is not null).Select(row => ((string)row.Header!, row.InputGesture!)));
    });

    /// <summary>A private key's menu takes another key, by the keys it shows, and never offers a password in its place.</summary>
    [Fact]
    public Task A_private_keys_menu_pastes_and_imports_another_key() => HeadlessSession.On(() =>
    {
        using var made = System.Security.Cryptography.ECDsa.Create();
        var key = made.ExportPkcs8PrivateKeyPem();
        using var shell = new RenderedShell("keypaste-field-menu-key-", vault =>
        {
            Seed(vault);
            vault.SetFields(new EntryName(string.Empty, "box"), [new FieldWrite("Private key", "not a key yet", Type: FieldType.PrivateKey)]);
        });
        Open(shell);

        var menu = RightClick(shell, Row(shell, "Private key"));
        Assert.Equal(["Private key", "Edit", "Copy name", "-", "Paste a private key", "Import a file…", "-", "Type and rules…", "Delete field"], Headers(menu));
        Assert.Equal(new KeyGesture(Key.V, _shown), menu.Items.OfType<MenuItem>().Single(row => row.Header as string == "Paste a private key").InputGesture);
        menu.Hide();

        shell.Clipboard.Plant(key);
        Row(shell, "Private key").Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.V, _shown == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
        shell.Window.KeyReleaseQwerty(PhysicalKey.V, _shown == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Session.Unlocked!.ReadField(new EntryName(string.Empty, "box"), "Private key") == key + "\n"; }, TimeSpan.FromSeconds(10), "the key was not pasted");
        AutomationSurface.AssertNothingExposes(shell.Window, key.Split('\n')[1]);
    });

    /// <summary>In a vault that can't be changed a private key's own commands go with the line above them.</summary>
    [Fact]
    public Task A_private_keys_menu_in_a_read_only_vault_keeps_one_line() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-key-read-only-", vault =>
        {
            Seed(vault);
            vault.SetFields(new EntryName(string.Empty, "box"), [new FieldWrite("Private key", "not a key yet", Type: FieldType.PrivateKey)]);
        });
        var detail = Open(shell).Detail!;
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        shell.Session.Changes.Look();
        shell.Settle();
        Assert.True(detail.IsReadOnlyVault);

        Assert.Equal(["Private key", "Copy name", "-", "Type and rules…"], Headers(RightClick(shell, Row(shell, "Private key"))));
    });

    /// <summary>Each system's own keys are shown: ⌘ on a Mac, Ctrl elsewhere.</summary>
    [Theory]
    [InlineData(true, KeyModifiers.Meta)]
    [InlineData(false, KeyModifiers.Control)]
    public Task The_menu_shows_the_keys_of_the_system_it_is_on(bool mac, KeyModifiers command) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-system-", Seed);
        var entries = Open(shell);
        var commands = new AppCommands(new AppCommandHost { Session = shell.Session, Shell = () => shell.Shell, Unlock = () => null, Window = () => shell.Window }, mac);

        var menu = commands.ContextMenu(entries.Detail!.Fields.Single(field => field.Name == "RESEND_API_KEY"))!.OfType<AppCommand>().ToList();

        Assert.Equal(new KeyGesture(Key.R, command), menu.Single(row => row.Header == "Reveal").Shown);
        Assert.Equal(new KeyGesture(Key.E, command), menu.Single(row => row.Header == "Edit").Shown);
        Assert.Null(menu.Single(row => row.Header == "Copy name").Shown);
        Assert.Null(menu.Single(row => row.Header == "Copy name").Tip);
    });

    /// <summary>A long name is cut in its heading rather than widening the menu past the window.</summary>
    [Fact]
    public Task A_long_name_is_cut_in_the_heading() => HeadlessSession.On(() =>
    {
        var name = new string('N', 200);
        using var shell = new RenderedShell("keypaste-field-menu-long-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "box" });
            vault.SetFields(new EntryName(string.Empty, "box"), [new FieldWrite(name, RenderedShell.FieldValue)]);
        });
        Open(shell);

        var menu = RightClick(shell, shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label?.StartsWith("NNN", StringComparison.Ordinal) == true));
        var heading = menu.Items.OfType<MenuItem>().First();

        Assert.True(heading.Bounds.Width < shell.Window.Bounds.Width / 2, $"the heading is {heading.Bounds.Width} wide");
        Assert.True(Assert.Single(heading.GetVisualDescendants().OfType<TextBlock>()).TextLayout.TextLines[0].HasCollapsed);
        menu.Hide();
    });

    /// <summary>
    /// At the design's width the focused row's buttons show their words and keys, the row's Edit key giving way to them; in a narrow window they
    /// are icons, and the room they decide by is the same whatever the value holds.
    /// </summary>
    [Theory]
    [InlineData(DesktopSystem.MacOS)]
    [InlineData(DesktopSystem.Windows)]
    [InlineData(DesktopSystem.Linux)]
    public Task The_focused_rows_buttons_show_their_keys_where_they_fit(object system) => HeadlessSession.On(() =>
    {
        using var restore = new DrawnAs((DesktopSystem)system);
        using var shell = new RenderedShell("keypaste-field-menu-room-", vault =>
        {
            Seed(vault);
            vault.SetFields(new EntryName(string.Empty, "box"), [new FieldWrite("SHORT", "x"), new FieldWrite("LONG", new string('y', 120))]);
        });
        Open(shell);

        foreach (var (width, words) in new[] { (1280d, true), (720d, false), (1280d, true) })
        {
            shell.Window.Width = width;
            shell.Settle();

            foreach (var name in new[] { "SHORT", "LONG", "RESEND_API_KEY" })
            {
                var row = Row(shell, name);
                row.Focus(NavigationMethod.Tab);
                shell.Settle();
                var cell = row.GetVisualDescendants().OfType<CopyableValue>().Single();
                var shown = cell.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
                Assert.Equal(words, shown.Contains(ShortcutText.Chord("R")));
                Assert.Equal(words, shown.Contains("Reveal"));
                Assert.Equal(words, cell.CopyButton.GetVisualDescendants().OfType<KpIcon>().Any(icon => icon.Icon == "return" && icon.IsEffectivelyVisible));
                Assert.DoesNotContain(ShortcutText.EditHint, shown);
            }
        }
    });

    /// <summary>The menu key and Shift+F10 open the focused row's menu, and once it closes the keys it showed do what it said on that row.</summary>
    [Fact]
    public Task The_menu_opens_from_the_keyboard_and_its_keys_work_on_the_row_it_leaves() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-keys-", Seed);
        var entries = Open(shell);
        var row = Row(shell, "RESEND_API_KEY");
        Assert.True(row.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        var cell = row.GetVisualDescendants().OfType<CopyableValue>().Single();
        Assert.True(cell.KeyHints, "the focused row's buttons show no keys");
        Assert.Equal(ShortcutText.Chord("R"), cell.RevealToggle.KeyHint);
        Assert.Contains(cell.CopyButton.GetVisualDescendants().OfType<KpIcon>(), hint => hint.Classes.Contains("key-hint") && hint.Icon == "return");

        foreach (var (key, modifiers) in new[] { (PhysicalKey.F10, RawInputModifiers.Shift), (PhysicalKey.ContextMenu, RawInputModifiers.None) })
        {
            Press(shell, key, modifiers);
            var menu = Opened(row);
            Assert.Equal("RESEND_API_KEY", Headers(menu).First());
            Assert.True(cell.KeyHints, "the row lost its keys under its menu");
            // The row's Copy button is right above the menu's Copy, so the two show one sign for Return.
            var copy = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == "Copy");
            var sign = Assert.Single(copy.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_InputGestureText").GetVisualDescendants().OfType<KpIcon>());
            Assert.Equal((ShortcutText.ReturnIcon, cell.CopyButton.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Classes.Contains("key-hint")).Size), (sign.Icon, sign.Size));
            menu.Hide();
            RenderedShell.Drain();
        }

        var command = (RawInputModifiers)Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers;
        // A right-click gives the row the keyboard too, wherever it was.
        shell.Named<ListBox>("Rows").Focus();
        RightClick(shell, row).Hide();
        RenderedShell.Drain();
        Assert.True(row.IsFocused, "the row the menu was about does not hold the keyboard");
        Assert.True(cell.KeyHints);

        Press(shell, PhysicalKey.R, command);
        Assert.True(Hidden(row).IsRevealed);
        Press(shell, PhysicalKey.R, command);
        Assert.False(Hidden(row).IsRevealed);
        var sets = shell.Clipboard.SetCount;
        Press(shell, PhysicalKey.Enter);
        Copied(shell, sets);
        Assert.Equal(RenderedShell.FieldValue, shell.Clipboard.Content);
        Press(shell, PhysicalKey.E, command);
        Assert.True(entries.Detail!.IsEditing);
    });

    /// <summary>
    /// Return held on a menu row chooses it once: its repeats are no press on the field's row that takes the keyboard back, so Copy name leaves the
    /// name on the clipboard, Reveal copies nothing and Edit stays open. Once let go, Return works on the row again.
    /// </summary>
    [Theory]
    [InlineData("Copy")]
    [InlineData("Copy name")]
    [InlineData("Reveal")]
    [InlineData("Edit")]
    public Task Return_held_on_a_menu_row_does_not_act_on_the_field_once_the_menu_closes(string choice) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-held-", Seed);
        var entries = Open(shell);
        var row = Row(shell, "RESEND_API_KEY");
        Assert.True(row.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.F10, RawInputModifiers.Shift);
        var menu = Opened(row);
        var item = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == choice);
        for (var step = 0; !item.IsSelected; step++)
        {
            Assert.True(step < menu.Items.Count, $"the arrows never reach {choice}");
            Press(shell, PhysicalKey.ArrowDown);
        }

        for (var press = 0; press < 5; press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.False(menu.IsOpen);
        Assert.Equal(choice.StartsWith("Copy", StringComparison.Ordinal) ? 1 : 0, shell.Clipboard.SetCount);
        Assert.Equal(choice switch { "Copy" => RenderedShell.FieldValue, "Copy name" => "RESEND_API_KEY", _ => null }, shell.Clipboard.Content);
        Assert.Equal(choice == "Edit", entries.Detail!.IsEditing);

        if (choice != "Edit")
        {
            Assert.Equal(choice == "Reveal", Hidden(row).IsRevealed);
            Assert.True(row.IsFocused);
            var sets = shell.Clipboard.SetCount;
            Press(shell, PhysicalKey.Enter);
            Copied(shell, sets);
            Assert.Equal(RenderedShell.FieldValue, shell.Clipboard.Content);
        }
    });

    /// <summary>
    /// Type and rules lies over the rows, so the keyboard goes to it and Tab stays in it, never on a control it covers. The Return that chose it
    /// presses nothing in it, and Escape gives the field the keyboard back. Its ring shows whether the menu is gone by then or still fades.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Type_and_rules_holds_the_keyboard_until_Escape_gives_it_back_to_the_field(bool menuGoneFirst) => HeadlessSession.On(() =>
    {
        using var motion = menuGoneFirst ? DrivenMenuMotion.OverAtOnce() : null;
        using var shell = new RenderedShell("keypaste-field-menu-rules-", Seed);
        var detail = Open(shell).Detail!;
        var row = Row(shell, "RESEND_API_KEY");
        OpenRulesWithKeys(shell, row);

        var card = shell.Named<Border>("TypeAndRules");
        var type = shell.Named<Button>("TypeAndRulesType");
        Assert.True(type.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.Contains(":focus-visible", type.Classes);
        Assert.False(type.Flyout!.IsOpen, "the Return that chose Type and rules opened its types too");

        var stops = 0;
        do
        {
            Press(shell, PhysicalKey.Tab);
            Assert.True(card.IsKeyboardFocusWithin, $"Tab left for {shell.Window.FocusManager!.GetFocusedElement()}, which Type and rules covers");
            Assert.True(++stops < 10, "Tab never came back round");
        }
        while (!type.IsFocused);

        Press(shell, PhysicalKey.Escape);
        shell.Settle();
        Assert.Null(detail.TypeAndRules);
        Assert.True(row.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.Contains(":focus-visible", row.Classes);
    });

    /// <summary>However a key closes Type and rules, its field has the keyboard with its ring; a click outside leaves it without one.</summary>
    [Theory]
    [InlineData("a type", "Region")]
    [InlineData("a type, then Cancel", "RESEND_API_KEY")]
    [InlineData("Starts hidden", "Runbook")]
    [InlineData("a click outside", "RESEND_API_KEY")]
    public Task Type_and_rules_opened_with_keys_leaves_the_ring_on_its_field(string closing, string label) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-rules-close-", vault =>
        {
            Seed(vault);
            vault.SetFields(new EntryName(string.Empty, "box"), [new FieldWrite("Runbook", "Restart it.", Protect: false, Type: FieldType.Note)]);
        });
        var detail = Open(shell).Detail!;
        OpenRulesWithKeys(shell, Row(shell, label));

        switch (closing)
        {
            case "Starts hidden":
                PressOn(shell.Named<ToggleSwitch>("TypeAndRulesHidden"), PhysicalKey.Space);
                break;
            case "a click outside":
                shell.Window.MouseDown(new Point(shell.Window.Width / 2, 4), MouseButton.Left);
                shell.Window.MouseUp(new Point(shell.Window.Width / 2, 4), MouseButton.Left);
                break;
            default:
                var type = shell.Named<Button>("TypeAndRulesType");
                PressOn(type, PhysicalKey.Enter);
                var menu = ((FieldTypeMenuView)((Flyout)type.Flyout!).Content!).GetVisualDescendants().OfType<Button>();
                var wanted = closing == "a type" ? FieldType.Secret : FieldType.Text;
                var choice = menu.Single(option => option.DataContext is FieldTypeOption { } offered && offered.Type == wanted);
                Assert.True(choice.Focus(NavigationMethod.Tab));
                var at = TopLevel.GetTopLevel(choice)!;
                at.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                at.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                shell.Settle();
                break;
        }

        if (closing == "a type, then Cancel")
        {
            Assert.True(detail.ShowsLoosening);
            PressOn(shell.Named<Button>("CancelLoosening"), PhysicalKey.Enter);
        }

        Eventually.Holds(() => { shell.Settle(); return !detail.IsSaving; }, TimeSpan.FromSeconds(10), "the field was not saved");
        Assert.Null(detail.TypeAndRules);
        Assert.False(detail.ShowsLoosening);
        var row = Row(shell, label);
        var focused = Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.True(row.IsKeyboardFocusWithin, $"the keyboard is on {focused}");
        Assert.Equal(closing != "a click outside", focused.Classes.Contains(":focus-visible"));

        void PressOn(Control control, PhysicalKey key)
        {
            Assert.True(control.Focus(NavigationMethod.Tab));
            Press(shell, key);
            shell.Settle();
        }
    });

    /// <summary>Nor do the repeats of a Return that answered a question over the page, which gives the row its keyboard back.</summary>
    [Fact]
    public Task Return_held_on_a_questions_button_does_not_act_on_the_field_behind_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-held-question-", Seed);
        Open(shell);
        var row = Row(shell, "RESEND_API_KEY");
        Assert.True(row.Focus(NavigationMethod.Tab));
        shell.Shell.AskDiscard("this edit", () => { });
        shell.Settle();
        shell.Named<Button>("KeepDraft").Focus(NavigationMethod.Tab);

        for (var press = 0; press < 5; press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.True(row.IsFocused);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    /// <summary>Reveal draws the value in its row as the eye does, and nothing the menu or the window publishes holds it, shown or hidden.</summary>
    [Theory]
    [InlineData("RESEND_API_KEY", RenderedShell.FieldValue)]
    [InlineData("Password", RenderedShell.Current)]
    public Task Reveal_shows_the_value_in_its_row_alone(string field, string value) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-reveal-", Seed);
        Open(shell);
        var row = Row(shell, field);

        var menu = RightClick(shell, row);
        Assert.False(Hidden(row).IsRevealed);
        AutomationSurface.AssertNothingExposes((Control)TopLevel.GetTopLevel(menu.Items.OfType<MenuItem>().First())!, value);
        Choose(menu, "Reveal");

        Assert.True(Hidden(row).IsRevealed, "Reveal showed nothing");
        Assert.Equal(value, Hidden(row).Rendered);
        AutomationSurface.AssertNothingExposes(shell.Window, value);

        // A menu never lies over a shown value, so the next one hides it and offers Reveal again.
        menu = RightClick(shell, row);
        Assert.False(Hidden(row).IsRevealed);
        Assert.Contains("Reveal", Headers(menu));
        menu.Hide();
    });

    /// <summary>Copy goes through the row's own copy: a secret on the clipboard, counted as a use and cleared when its time is up.</summary>
    [Theory]
    [InlineData("RESEND_API_KEY", RenderedShell.FieldValue)]
    [InlineData("Password", RenderedShell.Current)]
    [InlineData("One-time code", null)]
    public Task Copy_counts_and_clears_as_the_button_does(string field, string? value) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-copy-", Seed);
        Open(shell);

        Choose(RightClick(shell, Row(shell, field)), "Copy");
        Copied(shell, 0);

        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting, "the copied value is not counting down");
        if (value is null)
        {
            Assert.Matches("^[0-9]{6}$", shell.Clipboard.Content);
        }
        else
        {
            Assert.Equal(value, shell.Clipboard.Content);
        }

        Assert.Equal(1, Uses(shell));
        shell.Clock.Advance(TimeSpan.FromMinutes(5));
        Eventually.Holds(() => { RenderedShell.Drain(); return string.IsNullOrEmpty(shell.Clipboard.Content); }, TimeSpan.FromSeconds(10), "the copied value stayed on the clipboard");
    });

    /// <summary>A name is no secret: Copy name copies it as text the clipboard keeps, and counts no use of the item.</summary>
    [Fact]
    public Task Copy_name_copies_the_name_alone() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-name-", Seed);
        Open(shell);

        Choose(RightClick(shell, Row(shell, "RESEND_API_KEY")), "Copy name");
        Copied(shell, 0);

        Assert.Equal("RESEND_API_KEY", shell.Clipboard.Content);
        Assert.False(shell.Clipboard.ContentWasSetAsASecret);
        Assert.False(shell.Shell.Clipboard.IsCounting);
        Assert.Equal(0, Uses(shell));
    });

    /// <summary>Edit opens the item in the row the menu was opened on, though the keyboard was elsewhere.</summary>
    [Theory]
    [InlineData("Region")]
    [InlineData("Website")]
    public Task Edit_opens_on_the_menus_field(string field) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-edit-", Seed);
        var entries = Open(shell);
        shell.Named<ListBox>("Rows").Focus();
        var row = Row(shell, field);

        Choose(RightClick(shell, row), "Edit");
        shell.Settle();

        Assert.True(entries.Detail!.IsEditing);
        var focused = Assert.IsAssignableFrom<Visual>(shell.Window.FocusManager?.GetFocusedElement());
        Assert.True(row.IsVisualAncestorOf(focused) || ((Visual)row.GetVisualParent()!).IsVisualAncestorOf(focused) && field == "Region", $"{focused} is not in {field}'s row");
    });

    /// <summary>A row with no value, and every row while the item is edited, keeps the item's menu.</summary>
    [Fact]
    public Task An_empty_row_keeps_the_items_menu() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-menu-empty-", Seed);
        Open(shell, "bare");

        Assert.False(AppCommands.HasContextMenu(Row(shell, "Username").DataContext));
        var entries = Open(shell);
        var username = Row(shell, "Username").DataContext;
        Assert.True(AppCommands.HasContextMenu(username));
        entries.Detail!.EditCommand.Execute(null);
        Assert.False(AppCommands.HasContextMenu(username));
    });

    private static int Uses(RenderedShell shell) => shell.Session.Unlocked!.ReadUses().Values.Sum(use => (int)use.Count);
}
