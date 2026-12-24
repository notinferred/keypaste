using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// Filling in an item from the keyboard: Tab goes from box to box, then to Add field, Cancel and Save, and Shift+Tab goes back the same way. The buttons
/// beside a box are in the box's menu instead, which does what they do and gives the keyboard back.
/// </summary>
[Trait("Level", "UI")]
public sealed class BoxTabTests
{
    private const string _notes = "Rotate in June.\nAsk Sam.";

    private static void Seed(Vault vault)
    {
        var box = new EntryName(string.Empty, "box");
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", Password = RenderedShell.Current, Url = "https://box.example", Notes = _notes });
        vault.SetFields(
            box,
            [
                new FieldWrite("RESEND_API_KEY", RenderedShell.FieldValue),
                new FieldWrite("Region", "eu-west", Protect: false, Type: FieldType.Text),
                new FieldWrite("Active", "true", Type: FieldType.Checkbox),
                new FieldWrite("Renews", "2027-01-31", Type: FieldType.Date),
            ]);
        vault.AddTag(box, "work");
    }

    private static EntriesViewModel Edit(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();
        entries.Detail!.EditCommand.Press();
        shell.Settle();
        return entries;
    }

    private static EntriesViewModel NewItem(RenderedShell shell, ItemTemplate? kind = null)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(kind ?? ItemTemplate.Login);
        shell.Settle();
        return entries;
    }

    private static Control Focused(RenderedShell shell) => Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    /// <summary>A stop by its row and what it is there, such as "Region name" and "Region", or by its own name outside a row.</summary>
    private static string Stop(Control stop) =>
        stop is not Button && stop.FindAncestorOfType<FieldRow>(includeSelf: true) is { } row
            ? stop is FieldRow ? $"the row {row.Label}" : stop.Classes.Contains("field-name") ? $"{Label(row)} name" : Label(row)
            : AutomationProperties.GetName(stop) is { Length: > 0 } spoken ? spoken : (stop as Button)?.Content as string ?? stop.Name ?? stop.GetType().Name;

    private static string Label(FieldRow row) => row.Label is { Length: > 0 } label ? label : "new";

    private static List<string> Walk(RenderedShell shell, string from, string to, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Named<Control>(from).Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        List<string> stops = [Stop(Focused(shell))];
        var last = shell.Named<Control>(to);

        while (!last.IsKeyboardFocusWithin)
        {
            Assert.True(stops.Count < 40, $"{to} was not reached: {string.Join(" → ", stops)}");
            Press(shell, PhysicalKey.Tab, modifiers);
            stops.Add(Stop(Focused(shell)));
            Assert.False(string.IsNullOrEmpty(ControlAutomationPeer.CreatePeerForElement(Focused(shell)).GetName()), $"{stops[^1]} has no name a screen reader says");
        }

        return stops;
    }

    private static void WalksBothWays(RenderedShell shell, string first, string last, params string[] expected)
    {
        Assert.Equal(string.Join(" → ", expected), string.Join(" → ", Walk(shell, first, last)));
        Assert.Equal(string.Join(" → ", expected.Reverse()), string.Join(" → ", Walk(shell, last, first, RawInputModifiers.Shift)));
    }

    [Fact]
    public Task Tab_in_Edit_goes_through_every_box_then_Add_field_Cancel_and_Save() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tab-edit-", Seed);
        var entries = Edit(shell);

        string[] fields =
        [
            "Title", "Username", "Password", "Website", "Notes", "Tags", "Region name", "Region", "Active name", "Active",
            "Renews name", "Renews", "RESEND_API_KEY name", "RESEND_API_KEY",
        ];
        WalksBothWays(shell, "DraftTitle", "SaveEdit", [.. fields, "Add field", "Cancel", "Save"]);

        // A field added now takes its place after the others.
        entries.Detail!.BeginAddFieldCommand.Press();
        shell.Settle();
        WalksBothWays(shell, "DraftTitle", "SaveEdit", [.. fields, "new field name", "new field", "Add field", "Cancel", "Save"]);
        Assert.True(entries.Detail.IsEditing);
        Assert.False(entries.Detail.NotesChanged || entries.Detail.PasswordChanged, "Tab wrote into a box");

        // Then on to the rest of the window, past what the item only shows.
        shell.Named<Button>("SaveEdit").Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Tab);
        Assert.False(shell.Named<Control>("EntryPane").IsKeyboardFocusWithin, $"Save's Tab went to {Stop(Focused(shell))}");
    });

    [Fact]
    public Task A_box_that_swaps_or_is_off_keeps_the_order() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tab-swap-", Seed);
        var entries = Edit(shell);
        entries.Detail!.BeginAddFieldCommand.Press();
        shell.Settle();
        var added = entries.Detail.EditedFields.Single(field => field.IsNew);
        added.Name = "Host";
        shell.Settle();
        WindowInput.Click(shell.Window, shell.Window.GetVisualDescendants().OfType<Control>().Single(box => box is TextBox or SecretEditor && box.Name is "EditedFieldText" or "EditedFieldValue" && box.IsEffectivelyVisible && ReferenceEquals(box.DataContext, added)));
        WindowInput.Type(shell.Window, "ghp_0123456789abcdefghijABCDEFGHIJ012345");
        Assert.True(added.TakesSecret);
        Press(shell, PhysicalKey.Tab);
        Assert.Equal("Add field", Stop(Focused(shell)));
        Press(shell, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.IsType<SecretEditor>(Focused(shell));
        Assert.Equal("Host", Stop(Focused(shell)));

        shell.Named<Control>("ReplacementPassword").IsEnabled = false;
        shell.Settle();
        Assert.Equal(["Title", "Username", "Website"], Walk(shell, "DraftTitle", "DraftUrl"));
    });

    [Fact]
    public Task Tab_in_New_item_goes_through_every_box_then_Add_field_Cancel_and_Save_and_round() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tab-new-");
        var entries = NewItem(shell);
        WalksBothWays(shell, "NewItemTitle", "CreateItem", "Title", "Username", "Password", "Website", "Add setup key…", "Notes", "Add field", "Cancel", "Save");

        entries.NewItem!.AddFieldCommand.Press();
        shell.Settle();
        WalksBothWays(shell, "NewItemTitle", "CreateItem", "Title", "Username", "Password", "Website", "Add setup key…", "Notes", "new name", "new", "Add field", "Cancel", "Save");

        shell.Named<Button>("CreateItem").Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Tab);
        Assert.Equal("NewItemTile", Focused(shell).Name);
        Press(shell, PhysicalKey.Tab);
        Assert.Equal("NewItemTitle", Focused(shell).Name);
    });

    private static BoxMenu OpenBoxMenu(RenderedShell shell, PhysicalKey key = PhysicalKey.F10, RawInputModifiers modifiers = RawInputModifiers.Shift)
    {
        var box = Focused(shell);
        Press(shell, key, modifiers);
        var menu = Assert.IsType<BoxMenu>(box.ContextFlyout);
        Assert.True(menu.IsOpen, "the box's menu did not open");
        Assert.True(Menus.Presenter(menu).IsKeyboardFocusWithin, "the menu opened without the keyboard");
        return menu;
    }

    private static string Rows(MenuFlyout menu) => string.Join(", ", menu.Items.Select(row => row is MenuItem { Header: string words } ? words : "-"));

    private static void Choose(MenuFlyout menu, string words) => Menus.Choose(menu, menu.Items.OfType<MenuItem>().Single(row => row.Header as string == words));

    private static void Dismiss(RenderedShell shell, MenuFlyout menu)
    {
        Press(shell, PhysicalKey.Escape);
        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen, $"Escape left the menu open, the keyboard on {Focused(shell)}");
        RenderedShell.Drain();
    }

    /// <summary>Only what the row has, what fills or shows the value first, then the rest, then the text commands.</summary>
    [Fact]
    public Task A_box_s_menu_holds_what_the_buttons_of_its_row_do() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-menu-", Seed);
        var entries = Edit(shell);
        const string text = "Cut, Copy, Paste, -, Select all";
        const string secret = "Cut, Copy, Paste, Select all";

        Assert.Equal(text, MenuOf("DraftTitle"));
        Assert.Equal(text, MenuOf("DraftUrl"));
        Assert.Equal($"Generate a password, -, {secret}", MenuOf("ReplacementPassword"));
        Assert.Equal(secret, MenuOf("DraftNotes"));
        Assert.Equal($"Remove the tag work, -, {text}", MenuOf("EditTag"));
        Assert.Equal($"Change type…, Move up, Move down, Remove field, -, {text}", MenuOf("EditedFieldText", "Region"));
        Assert.Equal("Change type…, Move up, Move down, Remove field", MenuOf("EditedFieldCheck", "Active"));
        Assert.Equal($"Change type…, Move up, Move down, Remove field, -, {text}", MenuOf("EditedFieldDate", "Renews"));
        Assert.Equal($"Generate a value, -, Change type…, Move up, Move down, Remove field, -, {secret}", MenuOf("EditedFieldValue", "RESEND_API_KEY"));
        Assert.True(entries.Detail!.IsEditing);

        string MenuOf(string name, string? field = null)
        {
            var box = shell.Window.GetVisualDescendants().OfType<Control>().Single(found => found.Name == name && found.IsEffectivelyVisible && (field is null || (found.DataContext as EditedFieldRow)?.DisplayName == field));
            box.BringIntoView();
            box.Focus(NavigationMethod.Tab);
            RenderedShell.Drain();
            var menu = OpenBoxMenu(shell);
            var rows = Rows(menu);
            Dismiss(shell, menu);
            Assert.True(box.IsKeyboardFocusWithin, $"{name}'s menu closed on {Focused(shell)}");
            return rows;
        }
    });

    /// <summary>Reveal shows the value once the menu has closed, with the keyboard back in the box and its selection as it was.</summary>
    [Fact]
    public Task Reveal_from_a_box_s_menu_shows_the_value_after_the_menu_closes() => HeadlessSession.On(() =>
    {
        const string typed = "SENTINEL-TYPED-91c2";
        using var shell = new RenderedShell("keypaste-box-reveal-");
        NewItem(shell);
        var password = shell.Named<MaskedInput>("NewEntryPassword");
        password.Editor!.Focus(NavigationMethod.Tab);
        WindowInput.Type(shell.Window, typed);
        password.Editor.Select(8, 3);
        var cell = password.GetVisualDescendants().OfType<RevealedValue>().Single();

        var menu = OpenBoxMenu(shell);
        Assert.Equal("Reveal, Generate a password, -, Cut, Copy, Paste, Select all", Rows(menu));
        Assert.All(menu.Items.OfType<MenuItem>(), row => Controls.AutomationSurface.AssertNothingExposes(row, typed));
        Press(shell, PhysicalKey.Enter);
        Menus.WaitOutTheExit(menu);
        RenderedShell.Drain();

        Assert.False(menu.IsOpen);
        Assert.True(cell.IsRevealed, "the value hid again as the menu closed");
        Back();

        menu = OpenBoxMenu(shell);
        Assert.Equal("Hide, Generate a password, -, Cut, Copy, Paste, Select all", Rows(menu));
        Choose(menu, "Hide");
        Assert.False(cell.IsRevealed);
        Back();

        void Back()
        {
            Assert.Same(password.Editor, Focused(shell));
            Assert.Equal((3, 5, 3), (password.Editor.SelectionStart, password.Editor.SelectionLength, password.Editor.Caret));
        }
    });

    /// <summary>Generate, Change type…, Move and Remove act on the row and leave the keyboard in its box.</summary>
    [Fact]
    public Task A_box_s_menu_gives_the_keyboard_back_after_what_it_does() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-does-", Seed);
        var entries = Edit(shell);
        shell.Named<SecretEditor>("ReplacementPassword").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Choose(OpenBoxMenu(shell), "Generate a password");
        Assert.True(entries.Detail!.HasGeneratorPopover, "Generate opened nothing");
        Press(shell, PhysicalKey.Escape);
        shell.Settle();
        Assert.Equal("ReplacementPassword", Focused(shell).Name);

        var region = Box("Region");
        region.Focus();
        region.SelectionStart = 2;
        region.SelectionEnd = 4;
        Choose(OpenBoxMenu(shell), "Move down");
        shell.Settle();
        Assert.Equal(["Active", "Region"], entries.Detail.EditedFields.Where(field => field.IsNamed).Take(2).Select(field => field.Name));
        Back("Move down");

        Choose(OpenBoxMenu(shell), "Change type…");
        shell.Settle();
        Assert.False(Box("Region").IsKeyboardFocusWithin, "the type menu did not take the keyboard");
        Press(shell, PhysicalKey.Escape);
        shell.Settle();
        Back("Change type…");

        Choose(OpenBoxMenu(shell), "Remove field");
        shell.Settle();
        Assert.DoesNotContain(entries.Detail.EditedFields, field => field.Name == "Region");
        Assert.Equal("Renews name", Stop(Focused(shell)));

        var tag = shell.Named<Control>("TagsEditor").GetVisualDescendants().OfType<TextBox>().Single();
        tag.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Choose(OpenBoxMenu(shell), "Remove the tag work");
        Assert.Empty(entries.Detail.DraftTags);
        Assert.Same(tag, Focused(shell));

        void Back(string after)
        {
            var box = Box("Region");
            Assert.True(ReferenceEquals(box, Focused(shell)), $"after {after} the keyboard was on {Stop(Focused(shell))}");
            Assert.Equal((2, 4), (box.SelectionStart, box.SelectionEnd));
        }

        TextBox Box(string field) => shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldText" && box.IsEffectivelyVisible && (box.DataContext as EditedFieldRow)?.Name == field);
    });

    /// <summary>On a Mac, Control+Return opens the box's menu, and nothing else hears it: it saves nothing and adds no line to a note.</summary>
    [Theory]
    [InlineData(true, "MacOS")]
    [InlineData(false, "MacOS")]
    [InlineData(false, "Windows")]
    public Task Control_Return_opens_the_menu_on_a_Mac_and_neither_saves_nor_adds_a_line(bool edit, string system) => HeadlessSession.On(() =>
    {
        var was = DrawnSystem.Current;
        DrawnSystem.Current = Enum.Parse<DesktopSystem>(system);

        try
        {
            using var shell = new RenderedShell("keypaste-control-return-", Seed);
            var entries = edit ? Edit(shell) : NewItem(shell);

            foreach (var name in edit ? new[] { "DraftNotes", "ReplacementPassword", "DraftTitle" } : ["NewItemNotes", "NewItemTitle"])
            {
                var box = shell.Named<Control>(name);
                box.Focus(NavigationMethod.Tab);
                RenderedShell.Drain();
                Press(shell, PhysicalKey.Enter, RawInputModifiers.Control);
                var menu = Assert.IsType<BoxMenu>(box.ContextFlyout);
                Assert.Equal(system == "MacOS", menu.IsOpen);

                if (menu.IsOpen)
                {
                    Dismiss(shell, menu);
                    Assert.Same(box, Focused(shell));
                }
            }

            Assert.True(edit ? entries.Detail!.IsEditing : entries.IsAdding, "it saved");

            if (edit)
            {
                Assert.False(entries.Detail!.NotesChanged, "a line was added");
            }
            else if (system == "MacOS")
            {
                Assert.Equal(string.Empty, entries.NewItem!.Notes ?? string.Empty);
            }
        }
        finally
        {
            DrawnSystem.Current = was;
        }
    });

    [Theory]
    [InlineData("MacOS", "⌃↩")]
    [InlineData("Windows", "Shift F10")]
    public Task The_buttons_beside_a_box_say_the_key_that_opens_its_menu(string system, string keys) => HeadlessSession.On(() =>
    {
        var was = DrawnSystem.Current;
        DrawnSystem.Current = Enum.Parse<DesktopSystem>(system);

        try
        {
            using var shell = new RenderedShell("keypaste-box-tips-");
            NewItem(shell);
            Assert.Equal($"Generate a password · {keys} opens the menu", ToolTip.GetTip(shell.Named<Button>("NewEntryGenerate")));
            Assert.Equal($"Reveal · {keys} opens the menu", ToolTip.GetTip(shell.Named<MaskedInput>("NewEntryPassword").Eye!));
        }
        finally
        {
            DrawnSystem.Current = was;
        }
    });
}
