using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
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
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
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

    });

    /// <summary>
    /// What can be pressed in Edit besides the boxes follows Save in the order it stands, then the rest of the window: a code's Copy, Change password…, an
    /// attachment's Save… and Details' choices. So nothing in it takes the mouse alone, unless a box's menu has it.
    /// </summary>
    [Fact]
    public Task After_Save_Tab_goes_to_everything_else_Edit_offers_the_mouse() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tab-after-", picker: new FakeVaultFilePicker(), seed: vault =>
        {
            Seed(vault);
            var box = new EntryName(string.Empty, "box");
            Assert.True(vault.SetTotp(box, "JBSWY3DPEHPK3PXP"));
            using var content = new MemoryStream([1, 2, 3]);
            Assert.True(vault.AddAttachment(box, "server.crt", content, out _));
        });
        Edit(shell);
        var pane = shell.Named<Control>("EntryPane");
        var save = shell.Named<Button>("SaveEdit");
        List<Control> before = [], after = [];
        shell.Named<Control>("DraftTitle").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        for (var into = before; pane.IsKeyboardFocusWithin; Press(shell, PhysicalKey.Tab))
        {
            var stop = Focused(shell);
            Assert.True(before.Count + after.Count < 60, "Tab went round inside the pane");
            into.Add(stop);

            if (stop == save)
            {
                into = after;
            }
        }

        Assert.Same(save, before[^1]);
        var names = after.Select(stop => stop.Name).ToList();
        string[] expected = ["SaveAttachment", "ChangePassword", "ChecksChoice", "BrowserFillChoice"];
        Assert.Equal(expected, names.Where(expected.Contains));
        var tops = after.Select(stop => stop.TranslatePoint(default, shell.Named<Control>("ItemColumn"))!.Value.Y + (stop.Bounds.Height / 2)).ToList();
        Assert.True(tops.Zip(tops.Skip(1)).All(pair => pair.First <= pair.Second + 1), $"after Save: {string.Join(" → ", after.Select(Stop))}");

        var missed = pane.GetVisualDescendants().OfType<Control>()
            .Where(part => part is Button or ComboBox or TextBox or SecretEditor && part is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } && part.TemplatedParent is not (ComboBox or CalendarDatePicker or ScrollBar))
            .Where(part => !before.Contains(part) && !after.Contains(part) && !(part is Button button && BoxMenu.GetIsAction(button)));
        Assert.Empty(missed.Select(Stop));

        // And back the same way.
        after[^1].Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        foreach (var stop in before.Concat(after).Reverse())
        {
            Assert.Equal(Stop(stop), Stop(Focused(shell)));
            Press(shell, PhysicalKey.Tab, RawInputModifiers.Shift);
        }
    });

    /// <summary>On a project variable's page the stage it is in, linked under its title, comes right after Save; in several stages there is no link there.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task A_variable_s_stage_follows_Save_both_ways(int stages) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tab-stage-", vault =>
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(ProjectVariables.Home("billing"), out _));
            Assert.Null(new EnvStore(vault).Set("billing", "dev", "STRIPE_KEY", RenderedShell.EnvValue).Refusal);

            if (stages > 1)
            {
                Assert.True(vault.AddTag(new EntryName("env/billing", "STRIPE_KEY"), "env:shop:prod"));
            }
        });
        shell.Shell.SearchBar.Run("stripe");
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        shell.Settle();
        items.Detail!.EditCommand.Press();
        shell.Settle();
        var link = shell.Named<Button>("VariableStage");
        var pane = shell.Named<Control>("EntryPane");
        Assert.Equal(stages == 1, link.IsEffectivelyVisible);
        shell.Named<Control>("DraftTitle").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        List<Control> stops = [];

        for (; pane.IsKeyboardFocusWithin; Press(shell, PhysicalKey.Tab))
        {
            Assert.True(stops.Count < 50, "Tab went round inside the pane");
            stops.Add(Focused(shell));
        }

        var save = stops.FindIndex(stop => stop.Name == "SaveEdit");
        Assert.True(save > 0);
        Assert.Equal(stages == 1 ? save + 1 : -1, stops.IndexOf(link));
        stops[^1].Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        foreach (var stop in Enumerable.Reverse(stops))
        {
            Assert.Same(stop, Focused(shell));
            Press(shell, PhysicalKey.Tab, RawInputModifiers.Shift);
        }
    });

    /// <summary>In every kind of new item each box is a stop, no button beside a box is one, and each of those is in the menu of a box in its row.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public Task Every_kind_of_new_item_goes_from_box_to_box(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tab-kinds-");
        var form = NewItem(shell, Enum.Parse<ItemTemplate>(name)).NewItem;
        Assert.NotNull(form);
        form.Database?.ChooseEngineCommand.Execute("PostgreSQL");
        form.AddFieldCommand.Press();
        shell.Settle();
        // A database's own rows stand over the form's.
        Control[] rows = [shell.Named<Control>("NewItemRows"), .. shell.Window.GetVisualDescendants().OfType<DatabaseFormView>()];
        shell.Named<Control>("NewItemTitle").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        List<Control> stops = [];

        while (!stops.Contains(Focused(shell)))
        {
            stops.Add(Focused(shell));
            Press(shell, PhysicalKey.Tab);
        }

        // What else can be pressed follows Save.
        string[] after = form.Database is null ? [] : ["PasteAddress", "DatabaseAdvanced"];
        Assert.Equal(["CancelNewItem", "CreateItem", .. after, "NewItemTile"], stops[^(3 + after.Length)..].Select(stop => stop.Name));
        Assert.Empty(stops.Where(stop => stop is Button and not CheckBox && rows.Any(part => part.IsVisualAncestorOf(stop)) && stop.Name is not ("AddNewItemField" or "AddNewItemNote" or "NewItemAddSetupKey") && !after.Contains(stop.Name)).Select(Stop));
        var boxes = rows.SelectMany(part => part.GetVisualDescendants()).OfType<Control>().Where(part => part is (TextBox or SecretEditor or CheckBox or ComboBox) and { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true }).ToList();
        Assert.NotEmpty(boxes);
        Assert.Empty(boxes.Except(stops).Select(Stop));

        foreach (var button in rows.SelectMany(part => part.GetVisualDescendants()).OfType<Button>().Where(button => BoxMenu.GetIsAction(button) && button.IsEffectivelyVisible))
        {
            var row = button.FindAncestorOfType<FieldRow>()!;
            Assert.True(boxes.Any(box => row.IsVisualAncestorOf(box) && box.ContextFlyout is BoxMenu), $"{Stop(button)} is in no box's menu");
        }
    });

    public static TheoryData<string> Kinds => [.. Enum.GetNames<ItemTemplate>()];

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
        Assert.True(entries.Detail!.HasGenerator, "Generate opened nothing");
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

    /// <summary>
    /// A key held a moment repeats. Those of the Return that opened the menu, or that was down before it opened, choose nothing in it, so no value shows; once
    /// let go, Return chooses, and what is held then does not reach the box, where it would save.
    /// </summary>
    [Theory]
    [InlineData("Control+Return")]
    [InlineData("Return down, then Shift+F10")]
    public Task A_key_held_as_the_menu_opens_chooses_nothing(string way) => HeadlessSession.On(() =>
    {
        var was = DrawnSystem.Current;
        DrawnSystem.Current = DesktopSystem.MacOS;

        try
        {
            using var shell = new RenderedShell("keypaste-box-held-");
            var entries = NewItem(shell);
            entries.NewItem!.Title = "held";
            var password = shell.Named<MaskedInput>("NewEntryPassword");
            password.Editor!.Focus(NavigationMethod.Tab);
            WindowInput.Type(shell.Window, "SENTINEL-TYPED-91c2");
            var cell = password.GetVisualDescendants().OfType<RevealedValue>().Single();
            var menu = (BoxMenu)password.Editor.ContextFlyout!;
            var held = way == "Control+Return" ? RawInputModifiers.Control : RawInputModifiers.Shift;

            if (way == "Control+Return")
            {
                Down(held);
            }
            else
            {
                // Down in the button that gave the box the keyboard, so the box never heard it.
                RowKeysHeld(shell);
                Press(shell, PhysicalKey.F10, RawInputModifiers.Shift);
            }

            for (var repeat = 0; repeat < 4; repeat++)
            {
                Down(held);
                Assert.True(menu.IsOpen, $"repeat {repeat + 1} closed the menu");
            }

            Assert.False(cell.IsRevealed, "a held key showed the value");
            shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, held);
            RenderedShell.Drain();

            Down();
            Menus.WaitOutTheExit(menu);
            RenderedShell.Drain();
            Down();
            Down();
            Assert.True(cell.IsRevealed, "a fresh Return did not choose Reveal");
            Assert.True(entries.IsAdding, "the Return that chose Reveal went on to save");
            shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();

            void Down(RawInputModifiers modifiers = RawInputModifiers.None)
            {
                shell.Window.KeyPressQwerty(PhysicalKey.Enter, modifiers);
                RenderedShell.Drain();
            }
        }
        finally
        {
            DrawnSystem.Current = was;
        }

        static void RowKeysHeld(RenderedShell shell)
        {
            var box = Focused(shell);
            shell.Window.Focusable = true;
            var swallow = true;
            shell.Window.AddHandler(InputElement.KeyDownEvent, (_, e) => e.Handled |= swallow, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
            swallow = false;
            Assert.Same(box, Focused(shell));
        }
    });

    /// <summary>Return held on a row of the menu, one the menu adds or one the box always had, stops there: it neither saves a new item nor an edit, nor writes over a note.</summary>
    [Theory]
    [InlineData("NewEntryPassword", "Reveal")]
    [InlineData("NewEntryPassword", "Generate a password")]
    [InlineData("NewEntryPassword", "Paste")]
    [InlineData("NewEntryPassword", "Select all")]
    [InlineData("DraftTitle", "Cut")]
    [InlineData("DraftTitle", "Copy")]
    [InlineData("DraftTitle", "Select all")]
    [InlineData("DraftNotes", "Paste")]
    [InlineData("DraftNotes", "Select all")]
    public Task Return_held_on_a_row_does_not_go_on_to_the_box(string name, string choice) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-held-row-", Seed);
        var edit = name != "NewEntryPassword";
        var entries = edit ? Edit(shell) : NewItem(shell);

        if (!edit)
        {
            entries.NewItem!.Title = "held";
        }

        var box = edit ? shell.Named<Control>(name) : shell.Named<MaskedInput>(name).Editor!;
        box.Focus(NavigationMethod.Tab);

        if (!edit)
        {
            WindowInput.Type(shell.Window, "SENTINEL-TYPED-91c2");
        }

        if (box is TextBox text)
        {
            (text.SelectionStart, text.SelectionEnd) = (0, 1);
        }

        RenderedShell.Drain();
        var length = (box as SecretEditor)?.MaskedLength;
        var menu = OpenBoxMenu(shell);

        for (var step = 0; Focused(shell) is not MenuItem { Header: string words } || words != choice; step++)
        {
            Assert.True(step < 15, $"{choice} was not reached");
            Press(shell, PhysicalKey.ArrowDown);
        }

        Hold(3);
        Menus.WaitOutTheExit(menu);
        Hold(5);
        Assert.True(edit ? entries.Detail!.IsEditing : entries.IsAdding, "the held Return went on to save");

        if (choice is "Select all" or "Reveal" || name == "DraftNotes")
        {
            Assert.Equal(length, (box as SecretEditor)?.MaskedLength);
        }

        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        if (choice == "Select all" && name != "DraftNotes")
        {
            Press(shell, PhysicalKey.Enter);
            shell.Settle();
            Assert.False(edit ? entries.Detail!.IsEditing : entries.IsAdding, "a fresh Return no longer saves");
        }

        void Hold(int repeats)
        {
            for (var repeat = 0; repeat < repeats; repeat++)
            {
                shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                RenderedShell.Drain();
            }
        }
    });

    /// <summary>A name's underscore is drawn, not taken as the mark of an access key, in a tag's row and any other.</summary>
    [Fact]
    public Task A_name_with_an_underscore_is_drawn_whole() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-underscore-", Seed);
        var detail = Edit(shell).Detail!;
        detail.DraftTag = "my_own_tag";
        detail.AddTagCommand.Press();
        shell.Settle();
        shell.Named<Control>("TagsEditor").GetVisualDescendants().OfType<TextBox>().Single().Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        var menu = OpenBoxMenu(shell);
        var row = Menus.Rows(menu).Single(row => row.Tag is Button { DataContext: { } tag } && AutomationProperties.GetName(row)?.Contains("my_own_tag", StringComparison.Ordinal) == true);
        var drawn = row.GetVisualDescendants().OfType<TextBlock>().Select(text => string.Concat(text.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString())));
        Assert.Contains("Remove the tag my_own_tag", drawn);
        Assert.Equal("Remove the tag my_own_tag", ControlAutomationPeer.CreatePeerForElement(row).GetName());
    });

    [Theory]
    [InlineData("NewEntryPassword", "Generate a password")]
    [InlineData("new", "Remove field")]
    public Task A_button_turned_off_while_the_menu_is_open_does_nothing(string box, string choice) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-off-");
        var form = NewItem(shell).NewItem!;
        form.AddFieldCommand.Press();
        shell.Settle();
        var into = box == "new" ? shell.Window.GetVisualDescendants().OfType<TextBox>().Single(found => found.Classes.Contains("field-name") && found.IsEffectivelyVisible) : (Control)shell.Named<MaskedInput>(box).Editor!;
        into.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        var menu = OpenBoxMenu(shell);
        var row = menu.Items.OfType<MenuItem>().Single(row => row.Header as string == choice);
        var button = into.FindAncestorOfType<FieldRow>()!.GetVisualDescendants().OfType<Button>().Single(found => found == row.Tag || (found.Flyout as ButtonMenu)?.Items.Contains(row.Tag) == true);
        button.IsEnabled = false;
        Choose(menu, choice);
        Assert.Single(form.CustomFields, field => !field.IsPreset);
        Assert.Same(into, Focused(shell));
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
