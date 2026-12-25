using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>Each fact a screen says once and not twice, each drawn in the real shell.</summary>
[Trait("Level", "UI")]
public sealed class EachFactOnceTests
{
    private const string _github = "github";

    private static IEnumerable<T> Shown<T>(RenderedShell shell)
        where T : Control =>
        shell.Window.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);

    /// <summary>A custom field's value, whose context menu holds its commands.</summary>
    private static CopyableValue FieldMenu(RenderedShell shell, string field) =>
        Shown<CopyableValue>(shell).Single(row => row.DataContext is EntryFieldRow candidate && candidate.Name == field);

    private static EntriesViewModel OpenGithub(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _github);
        RenderedShell.Drain();
        return entries;
    }

    /// <summary>Opens a control's menu: a button's own, or a row's context menu, as a right-click or the menu key asks for it.</summary>
    private static MenuFlyout PressMenu(Control menuButton)
    {
        menuButton.RaiseEvent(menuButton is CopyableValue ? new ContextRequestedEventArgs() : new RoutedEventArgs(Button.ClickEvent));
        RenderedShell.Drain();
        var menu = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(menuButton), exactMatch: false);
        Assert.True(menu.IsOpen);
        return menu;
    }

    private static List<string> Headers(MenuFlyout menu) =>
        [.. menu.Items.Select(item => item is MenuItem { Header: string header } ? header : "-")];

    private static void Choose(MenuFlyout menu, string header)
    {
        menu.Items.OfType<MenuItem>().Single(item => item.Header as string == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        RenderedShell.Drain();
    }

    /// <summary>A field's row holds its value and its eye and copy icon, named by the field, with its protection as its tooltip; the rest is its context menu, on while each command can run.</summary>
    [Fact]
    public Task A_fields_row_holds_only_its_value_and_icons_and_its_menu_holds_the_rest() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-row-");
        OpenGithub(shell);

        var value = FieldMenu(shell, "API_TOKEN");
        var row = value.GetVisualAncestors().OfType<FieldRow>().First();
        var more = Assert.Single(row.GetVisualDescendants().OfType<RowMenuButton>());
        Assert.Equal(new Button[] { value.RevealToggle!, value.CopyButton!, more }, row.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible));
        Assert.Equal("Copy API_TOKEN", AutomationProperties.GetName(value.CopyButton!));
        Assert.Equal("protected", ToolTip.GetTip(row));

        var menu = PressMenu(FieldMenu(shell, "API_TOKEN"));
        Assert.Equal(["API_TOKEN", "Copy", "Reveal", "Edit", "Copy name", "-", "Generate value…", "Type and rules…", "Delete field"], Headers(menu));
        Assert.All(menu.Items.OfType<MenuItem>(), item => Assert.True(item.IsEffectivelyEnabled, $"{item.Header} is off"));
        menu.Hide();
        RenderedShell.Drain();

        menu = PressMenu(FieldMenu(shell, "Region"));
        Assert.Equal(["Region", "Copy", "Reveal", "Edit", "Copy name", "-", "Type and rules…", "Delete field"], Headers(menu));
        menu.Hide();
    });

    [Fact]
    public Task A_fields_menu_acts_on_its_row_and_takes_the_keyboard_to_its_form() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-act-");
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;

        Choose(PressMenu(FieldMenu(shell, "API_TOKEN")), "Generate value…");
        Assert.True(detail.IsEditing, entries.Error);
        Assert.Same(detail.EditorOf("API_TOKEN").Value, detail.GeneratorPopover?.Target);
        detail.CancelCommand.Press();
        RenderedShell.Drain();

        Choose(PressMenu(FieldMenu(shell, "Region")), "Type and rules…");
        shell.Settle();
        Assert.Equal("Region", entries.Detail!.TypeAndRules?.Field);
        entries.Detail.TypeAndRules!.CloseCommand.Execute(null);
        shell.Settle();

        Choose(PressMenu(FieldMenu(shell, "API_TOKEN")), "Delete field");
        Assert.True(entries.Detail!.IsRemovingField);
        Assert.True(shell.Named<Button>("KeepField").IsFocused, "Cancel does not hold the keyboard over a removal");
    });

    /// <summary>The Item menu holds the same commands, on while the keyboard is in a field's row and off elsewhere.</summary>
    [Fact]
    public Task The_Item_menu_acts_on_the_field_holding_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-bar-");
        var entries = OpenGithub(shell);
        var field = shell.Commands.Menus.Single(menu => menu.Header == "Item").Entries.OfType<AppSubmenu>().Single(submenu => submenu.Header == "Field");
        AppCommand Command(string header) => field.Entries().OfType<AppCommand>().Single(command => command.Header == header);

        Assert.False(Command("Copy value").CanRun(), "Copy is on with no field in hand");

        FieldMenu(shell, "Region").CopyButton!.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        Assert.True(Command("Copy value").CanRun());
        Assert.False(Command("Generate value…").CanRun());
        Assert.True(Command("Type and rules…").CanRun());

        Command("Delete field").Run();
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsRemovingField);
    });

    /// <summary>Whichever menu opens, nothing stays revealed under it; and neither the menu nor its button carries a value.</summary>
    [Fact]
    public Task Opening_a_row_or_pane_menu_hides_a_value_and_no_name_holds_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-hide-");
        OpenGithub(shell);
        var value = Shown<RevealedValue>(shell).First(cell => AutomationProperties.GetName(cell) == "API_TOKEN");

        value.BeginReveal();
        Assert.True(value.IsRevealed);
        var menu = PressMenu(FieldMenu(shell, "API_TOKEN"));
        Assert.False(value.IsRevealed, "a value stayed shown under the row's menu");

        foreach (var header in Headers(menu))
        {
            Assert.DoesNotContain(RenderedShell.FieldValue, header, StringComparison.Ordinal);
        }

        menu.Hide();
        RenderedShell.Drain();

        value.BeginReveal();
        Assert.True(value.IsRevealed);
        var (paneMenu, _) = shell.OpenMenu("EntryMenu");
        Assert.False(value.IsRevealed, "a value stayed shown under the pane's menu");
        paneMenu.Hide();
        RenderedShell.Drain();

        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.FieldValue);
    });

    /// <summary>
    /// A login's empty username, password and website rows show, so a click on one fills it in place, but none offers a Copy or Reveal of what it
    /// does not hold, and nothing judges a password that is not there.
    /// </summary>
    [Fact]
    public Task An_items_empty_rows_offer_nothing_to_copy_or_reveal() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(
            "keypaste-empty-rows-",
            seed: vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "bare", Kind = ItemKind.Login });
                vault.SetFields(new EntryName(string.Empty, "bare"), [new FieldWrite("KEY", RenderedShell.FieldValue)]);
            });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "bare");
        RenderedShell.Drain();

        var labels = Shown<TextBlock>(shell).Where(block => block is { Name: "Label", TemplatedParent: FieldRow }).Select(block => block.Text).ToList();
        Assert.Contains("Username", labels);
        Assert.Contains("Password", labels);
        Assert.Contains("Website", labels);

        foreach (var name in new[] { "CopyUsername", "CopyPasswordValue", "CopyUrl" })
        {
            var value = shell.Named<CopyableValue>(name);
            // An empty row shows its placeholder in the value's place, so the value's cell, and its buttons with it, never draws.
            Assert.False(value.IsEffectivelyVisible && value.CopyButton.IsEffectivelyVisible && value.CopyButton.IsEffectivelyEnabled, $"{name} offers a Copy of nothing");
            Assert.False(value.IsEffectivelyVisible && value.RevealToggle.IsEffectivelyVisible, $"{name} offers a Reveal of nothing");
        }

        Assert.DoesNotContain(Shown<Border>(shell), card => card.Name == "SecurityCard");

        // Edit fills an empty row; a click on it edits nothing.
        shell.Tap(shell.Named<FieldRow>("PasswordRow"));
        Assert.False(entries.Detail!.IsEditing, "a click on the empty password row edited it");
        entries.Detail.EditCommand.Press();
        shell.Settle();
        Assert.True(shell.Named<SecretEditor>("ReplacementPassword").IsEffectivelyVisible, "Edit did not open the empty password row");
    });

    /// <summary>The masked password's copy icon names its action without advertising a disabled shortcut.</summary>
    [Fact]
    public Task The_password_copy_icon_says_what_it_copies() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-password-");
        OpenGithub(shell);
        var copy = shell.Named<CopyableValue>("CopyPasswordValue").CopyButton!;

        Assert.Equal("Copy Password", AutomationProperties.GetName(copy));
        Assert.Equal("Copy the password", ToolTip.GetTip(copy));
    });

    /// <summary>A row says its kind by its icon, named for a tooltip and a screen reader, and never again in words.</summary>
    [Fact]
    public Task A_row_says_its_kind_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-kind-once-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        var rows = shell.Named<ListBox>("Rows");
        var row = rows.ContainerFromItem(entries.Rows[0])!;
        Assert.DoesNotContain(row.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == entries.Rows[0].KindLabel);
        var mark = row.GetVisualDescendants().OfType<Panel>().First(panel => panel.Name == "KindMark");
        Assert.Equal(entries.Rows[0].KindLabel, AutomationProperties.GetName(mark));
        Assert.Equal(entries.Rows[0].KindLabel, ToolTip.GetTip(mark));

        // The tip answers anywhere in the mark, not only on the icon's strokes.
        var corner = mark.TranslatePoint(new Point(1, 1), shell.Window)!.Value;
        Assert.Contains(mark, shell.Window.GetInputElementsAt(corner));
    });

    /// <summary>Security is a place on the rail whose badge counts what needs review, and only its screen draws a finding.</summary>
    [Fact]
    public Task Security_counts_its_findings_on_the_rail_and_only_its_screen_draws_them() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell(
            "keypaste-recommendations-line-",
            seed: vault => vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "correct-horse-battery-staple-9", Notes = "STRIPE_SECRET_KEY=abc" }));
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        RenderedShell.Drain();
        var recommendations = shell.Shell.Recommendations;
        var count = recommendations.NeedsReview;
        Assert.True(count > 0);

        Assert.DoesNotContain(Shown<TextBlock>(shell), block => block.Text == "STRIPE_SECRET_KEY");
        Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture), shell.Shell.SecurityPlace.Count);
        Assert.True(shell.Shell.SecurityPlace.HasBadge);

        shell.Shell.SelectedFootPlace = shell.Shell.SecurityPlace;
        RenderedShell.Drain();

        Assert.Same(recommendations, shell.Shell.Content);
        Assert.False(shell.Shell.HasBack);
        Assert.Contains(Shown<TextBlock>(shell), block => block.Text == "STRIPE_SECRET_KEY");
        Assert.DoesNotContain(Shown<TextBlock>(shell), block => block.Text == "Needs review");

        // Leaving and coming back keeps the list, which the shell owns for the whole unlock.
        shell.Shell.GoTo(1);
        RenderedShell.Drain();
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        Assert.Equal(count, recommendations.NeedsReview);

        recommendations.DismissAsync(Assert.Single(recommendations.Rows)).Finish();

        foreach (var password in recommendations.Passwords.ToList())
        {
            recommendations.DismissAsync(password).Finish();
        }

        RenderedShell.Drain();
        Assert.Equal(string.Empty, shell.Shell.SecurityPlace.Count);
        Assert.False(shell.Shell.SecurityPlace.HasBadge);
    });

    [Fact]
    public Task Security_draws_no_badge_when_nothing_was_found() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-recommendations-none-");
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        RenderedShell.Drain();
        Assert.True(shell.Shell.Recommendations.IsEmpty);

        Assert.False(shell.Shell.SecurityPlace.HasBadge);
        Assert.DoesNotContain(shell.Named<ListBox>("FootNav").GetVisualDescendants().OfType<TextBlock>(), text => text.Classes.Contains("place-count") && text.IsEffectivelyVisible && text.Text?.Length > 0);
    });

    /// <summary>The chosen revision's card shows only what differs from now, and the row of the version that replaced it names what changed; a custom field's value is never read to say so.</summary>
    [Fact]
    public Task History_compares_only_what_changed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-compare-");
        shell.Open("revision");
        var history = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.History;
        var revision = history.Rows[0];
        history.Selected = revision;
        RenderedShell.Drain();

        Assert.True(revision.PasswordDiffers);
        Assert.False(revision.UsernameDiffers);
        Assert.False(revision.TitleDiffers);
        Assert.Equal("Changed Password", history.CurrentVersion!.What);
        Assert.Equal("Changed Password", shell.Named<TextBlock>("CurrentChanges").Text);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "RevisionFields" && text.IsEffectivelyVisible);
        Assert.True(shell.Named<RevealedValue>("RevisionPassword").IsEffectivelyVisible);
    });

    /// <summary>A revision differing only in what drawing leaves out still counts as changed, and one differing only in a field's value has nothing to compare, while its row names the field.</summary>
    [Fact]
    public Task History_compares_what_is_stored_and_says_what_it_does_not_compare() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-stored-");
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;
        detail.History.ToggleCommand.Press();

        detail.EditCommand.Press();
        detail.NewNotes.Replace("\u200B");
        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing, entries.Error);
        Assert.True(detail.History.Rows[0].NotesDiffer, "an invisible character read as unchanged");

        detail.EditCommand.Press();
        detail.EditorOf("Region").Value.Type('x');
        detail.SaveCommand.Press();
        shell.Settle();

        var replaced = detail.History.Rows[0];
        Assert.False(replaced.PasswordDiffers);
        Assert.False(replaced.NotesDiffer);
        Assert.False(replaced.FieldNamesDiffer);
        Assert.Equal(("Changed Region", "Added Notes"), (detail.History.CurrentVersion!.What, replaced.Words.What));
    });

    /// <summary>What was typed in the one-time code form is not lost to editing a field in place or to another act opened from a row's menu.</summary>
    [Fact]
    public Task A_rows_menu_asks_before_losing_what_was_typed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-draft-");
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;
        var token = detail.Fields.Single(field => field.Name == "API_TOKEN");

        detail.BeginSetTotpCommand.Press();
        detail.NewTotp.Type('t');
        RenderedShell.Drain();

        foreach (var (name, press) in new (string, Action)[]
        {
            ("Remove", () => token.RemoveCommand!.Press()),
            ("Generate", () => token.GenerateCommand.Press()),
            ("Edit", () => detail.EditCommand.Press()),
        })
        {
            press();
            RenderedShell.Drain();

            Assert.True(shell.Shell.HasDiscardPrompt, $"{name} did not ask");
            Assert.True(detail.IsSettingTotp);
            Assert.True(detail.NewTotp.HasValue, $"{name} lost the value");
            shell.Shell.KeepDraftCommand.Press();
            RenderedShell.Drain();
        }

        token.GenerateCommand.Press();
        RenderedShell.Drain();
        shell.Shell.ConfirmDiscardCommand.Press();
        RenderedShell.Drain();

        Assert.True(detail.IsEditing);
        Assert.False(detail.IsSettingTotp);
        Assert.Same(detail.EditorOf("API_TOKEN").Value, detail.GeneratorPopover?.Target);
    });

    /// <summary>A type chosen in Type and rules rebuilds the rows, and the keyboard stays on the field it acted on.</summary>
    [Fact]
    public Task Retyping_a_field_keeps_the_keyboard_on_its_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-retype-focus-");
        var entries = OpenGithub(shell);
        var field = shell.Commands.Menus.Single(menu => menu.Header == "Item").Entries.OfType<AppSubmenu>().Single(submenu => submenu.Header == "Field");

        Choose(PressMenu(FieldMenu(shell, "Region")), "Type and rules…");
        var secret = entries.Detail!.TypeAndRules!.Menu.Options.Single(option => option.Type == FieldType.Secret);
        secret.Command.Execute(secret);
        Eventually.Holds(() => { shell.Settle(); return entries.Detail!.Fields.Single(field => field.Name == "Region").IsProtected; }, TimeSpan.FromSeconds(10), "the type was not saved");

        Assert.True(FieldMenu(shell, "Region").CopyButton!.IsFocused, "the keyboard went nowhere");
        Assert.True(field.Entries().OfType<AppCommand>().Single(command => command.Header == "Copy value").CanRun());
    });

    /// <summary>An item with no password offers neither Copy password nor Rotate, which would replace it.</summary>
    [Fact]
    public Task An_item_with_no_password_offers_no_way_to_replace_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-no-password-actions-", seed: vault => vault.AddEntry(new VaultEntry { Title = "no password", Username = "me" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "no password");
        RenderedShell.Drain();
        var detail = entries.Detail!;

        Assert.False(detail.RotateCommand.CanExecute(null));
        var (menu, _) = shell.OpenMenu("EntryMenu");
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.Name == "RotateFromPane" && item.IsVisible);
        menu.Hide();
        var password = shell.Named<CopyableValue>("CopyPasswordValue");
        Assert.False(detail.CopyPasswordCommand.CanExecute(null));
        Assert.False(password.IsEffectivelyVisible && password.CopyButton.IsEffectivelyVisible && password.CopyButton.IsEffectivelyEnabled, "the empty password's row offers a Copy");
        Assert.True(shell.Named<TextBlock>("NoPassword").IsEffectivelyVisible, "the empty password's row does not say it takes one");
    });

    /// <summary>The buttons a selection adds leave Trash's note and table where they were.</summary>
    [Fact]
    public Task Choosing_a_Trash_row_moves_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-trash-still-");
        var entries = OpenGithub(shell);
        entries.DeleteCommand.Press();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = null;
        RenderedShell.Drain();
        var rows = Shown<ListBox>(shell).Single(list => AutomationProperties.GetName(list) == "Deleted items");
        var before = rows.TranslatePoint(default, shell.Window);

        trash.Selected = Assert.Single(trash.Rows);
        RenderedShell.Drain();

        Assert.True(shell.Named<Button>("RestoreButton").IsEffectivelyVisible);
        Assert.Equal(before, rows.TranslatePoint(default, shell.Window));
    });

    /// <summary>Trash explains itself once: its two actions appear with a selection, and no footnote or hint repeats it.</summary>
    [Fact]
    public Task Trash_says_its_explanation_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-trash-once-");
        var entries = OpenGithub(shell);
        entries.DeleteCommand.Press();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = null;
        RenderedShell.Drain();

        Assert.False(shell.Named<Button>("RestoreButton").IsEffectivelyVisible);
        Assert.DoesNotContain(Shown<TextBlock>(shell), block => block.Text?.Contains("format 4.1", StringComparison.Ordinal) == true);

        trash.Selected = Assert.Single(trash.Rows);
        RenderedShell.Drain();
        Assert.True(shell.Named<Button>("RestoreButton").IsEffectivelyVisible);
    });

    /// <summary>The process and the unlock leave Agents and are in Diagnostics, for a support request.</summary>
    [Fact]
    public Task Diagnostics_says_nothing_of_a_process_when_nothing_answers_agents()
    {
        return HeadlessSession.On(() =>
        {
            using var shell = new RenderedShell("keypaste-diagnostics-answering-");

            Assert.Equal(("No", string.Empty), (new DiagnosticsViewModel(shell.Session, shell.Home).AnsweringAgents, new DiagnosticsViewModel(shell.Session, shell.Home).AnsweringAgentsDetail));
        });
    }
}
