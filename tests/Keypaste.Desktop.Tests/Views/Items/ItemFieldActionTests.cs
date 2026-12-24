using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A field keeps only its own gestures, selections and copy confirmations when the pane reuses controls.</summary>
[Trait("Level", "UI")]
public sealed class ItemFieldActionTests
{
    private static void Seed(Vault vault)
    {
        foreach (var title in new[] { "First", "Second" })
        {
            vault.CreateEntry(
                new VaultEntry
                {
                    Title = title,
                    Kind = ItemKind.Login,
                    Username = "shared",
                    Password = title + "-password",
                    Notes = title + "-notes",
                    Url = $"https://{title}.example.test/",
                },
                [
                    new FieldWrite(Strings.URL, title + "-portal", Protect: false, Type: FieldType.Text),
                    new FieldWrite(Strings.TOTP, title + "-custom", Type: FieldType.Secret),
                ],
                []);
            Assert.True(vault.SetTotp(new EntryName(string.Empty, title), new string('A', 16)));
            Assert.True(vault.SetNoteHidden(new EntryName(string.Empty, title), "Notes", hidden: true));
        }
    }

    private static EntriesViewModel Open(RenderedShell shell)
    {
        shell.Window.Width = 1400;
        shell.Window.SetValue(CopyableValue.ClockProperty, shell.Clock);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        Select(shell, entries, "First");
        return entries;
    }

    private static void Select(RenderedShell shell, EntriesViewModel entries, string title)
    {
        entries.Selected = entries.Rows.Single(row => row.Title == title);
        shell.Settle();
        Assert.Equal(title, entries.Detail!.Name.Title);
    }

    private static CopyableValue NamedField(RenderedShell shell, string label) =>
        ItemEditTests.FieldRowOf(shell, label).GetVisualDescendants().OfType<CopyableValue>().Single();

    [Theory]
    [InlineData("CopyPasswordValue", false)]
    [InlineData("CopyPasswordValue", true)]
    [InlineData("CopyNotes", true)]
    [InlineData("CopyCode", false)]
    [InlineData("CopyUrl", false)]
    public Task Space_requires_a_fresh_press_after_the_focused_button_changes_items(string name, bool reveal) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-space-", Seed);
        var entries = Open(shell);
        var cell = shell.Named<CopyableValue>(name);
        var button = reveal ? cell.RevealToggle : name == "CopyUrl" ? cell.OpenButton : cell.CopyButton;
        Assert.True(button.Focus(NavigationMethod.Tab));

        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.Null(RevealedValue.Shown);
        Assert.Null(entries.Detail!.OpenUrlCommand.ExecutionTask);
        Select(shell, entries, "Second");
        Assert.Same(cell, shell.Named<CopyableValue>(name));
        Assert.True(button.IsFocused);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Settle();
        Assert.False(button.IsPressed);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.Null(RevealedValue.Shown);
        Assert.Null(entries.Detail!.OpenUrlCommand.ExecutionTask);

        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(reveal, RevealedValue.Shown is not null);
        Assert.Equal(name == "CopyUrl", entries.Detail!.OpenUrlCommand.ExecutionTask is not null);
        Assert.Equal(reveal || name == "CopyUrl" ? 0 : 1, shell.Clipboard.SetCount);
    });

    [Theory]
    [InlineData("menu")]
    [InlineData("navigate")]
    [InlineData("click")]
    public Task An_unfinished_reveal_cannot_follow_the_list_to_another_item(string route) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-list-", Seed);
        var entries = Open(shell);
        var button = shell.Named<CopyableValue>("CopyPasswordValue").RevealToggle;
        Assert.True(button.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Settle();
        var other = entries.Rows.Single(item => item.Title == "Second");
        switch (route)
        {
            case "menu":
                Assert.NotNull(shell.Commands.ContextMenu(other));
                break;
            case "navigate":
                shell.Shell.OpenEntry(other.Name);
                break;
            default:
                var list = shell.Named<ListBox>("Rows");
                var container = Assert.IsAssignableFrom<Control>(list.ContainerFromItem(other));
                WindowInput.Reveal(shell.Window, container);
                shell.Tap(container);
                break;
        }

        shell.Settle();
        Assert.Equal("Second", Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.Name.Title);
        Assert.Null(RevealedValue.Shown);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Settle();
        Assert.Null(RevealedValue.Shown);
    });

    [Theory]
    [InlineData("CopyPasswordValue")]
    [InlineData("CopyCode")]
    public Task Held_keys_on_Copy_cannot_repeat_or_act_on_the_next_item(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-repeat-", Seed);
        var entries = Open(shell);
        var button = shell.Named<CopyableValue>(name).CopyButton;
        Assert.True(button.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(1, shell.Clipboard.SetCount);
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(1, shell.Clipboard.SetCount);

        Select(shell, entries, "Second");
        Assert.True(button.IsFocused);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.False(entries.Detail!.IsEditing);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal(2, shell.Clipboard.SetCount);

        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Select(shell, entries, "First");
        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(2, shell.Clipboard.SetCount);
        Assert.False(button.IsPressed);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_held_reveal_key_cannot_reveal_the_next_item(bool shortcut) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-reveal-", Seed);
        var entries = Open(shell);
        var key = shortcut ? PhysicalKey.R : PhysicalKey.Enter;
        var command = Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
            ? RawInputModifiers.Meta : RawInputModifiers.Control;
        var modifiers = shortcut ? command : RawInputModifiers.None;
        Control target = shortcut ? shell.Named<FieldRow>("PasswordRow")
            : shell.Named<CopyableValue>("CopyPasswordValue").RevealToggle;
        Assert.True(target.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Settle();
        Assert.NotNull(RevealedValue.Shown);
        Select(shell, entries, "Second");
        Assert.True(target.IsFocused);
        Assert.Null(RevealedValue.Shown);
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
        Assert.Null(RevealedValue.Shown);
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
        Assert.NotNull(RevealedValue.Shown);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public Task A_modified_click_must_end_on_the_same_website_and_item(bool changeItem, bool releaseElsewhere) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-link-", Seed);
        var entries = Open(shell);
        var text = shell.Named<SelectableValueText>("UrlText");
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        WindowInput.Reveal(shell.Window, text);
        shell.Hover(text);
        shell.Window.MouseDown(TextPoint(text), MouseButton.Left, command);
        shell.Settle();
        if (changeItem)
        {
            Select(shell, entries, "Second");
        }

        Assert.Same(text, shell.Named<SelectableValueText>("UrlText"));
        Assert.Null(entries.Detail!.OpenUrlCommand.ExecutionTask);
        var end = TextPoint(releaseElsewhere ? shell.Named<SelectableValueText>("UsernameText") : text);
        Assert.Equal(releaseElsewhere, end != TextPoint(text));
        shell.Window.MouseMove(end);
        shell.Window.MouseUp(end, MouseButton.Left, command);
        shell.Settle();
        Assert.Equal(!changeItem && !releaseElsewhere, entries.Detail!.OpenUrlCommand.ExecutionTask is not null);

        Point TextPoint(Control target) => target.TranslatePoint(new Point(6, target.Bounds.Height / 2), shell.Window)!.Value;
    });

    [Theory]
    [InlineData("UsernameText")]
    [InlineData("UrlText")]
    public Task A_text_selection_ends_when_the_item_changes_even_if_the_text_is_identical(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-selection-", Seed);
        var entries = Open(shell);
        var text = shell.Named<SelectableValueText>(name);
        Assert.True(text.Focus(NavigationMethod.Tab));
        text.SelectionStart = 1;
        text.SelectionEnd = 5;
        Assert.NotEmpty(text.SelectedText!);
        Select(shell, entries, "Second");
        Assert.Same(text, shell.Named<SelectableValueText>(name));
        Assert.True(string.IsNullOrEmpty(text.SelectedText));
        Assert.Equal(0, text.SelectionStart);
        Assert.Equal(0, text.SelectionEnd);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.True(text.IsFocused);
        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        shell.Settle();
        Assert.True(shell.Clipboard.Content == (name == "UrlText" ? entries.Detail!.Url : entries.Detail!.Username));
        Assert.False(shell.Clipboard.ContentWasSetAsASecret);
    });

    [Theory]
    [InlineData("CopyUrl")]
    [InlineData("CopyCode")]
    public Task Identical_labels_do_not_share_a_confirmation(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-label-", Seed);
        Open(shell);
        var standard = shell.Named<CopyableValue>(name);
        var custom = NamedField(shell, standard.Subject!);
        Assert.Equal(standard.Subject, custom.Subject);
        standard.Copy();
        shell.Settle();
        Assert.True(standard.ShowsCheck);
        Assert.False(custom.ShowsCheck);
        custom.Copy();
        shell.Settle();
        Assert.True(custom.ShowsCheck);
        Assert.False(standard.ShowsCheck);
        Assert.Equal(2, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task Search_confirms_only_the_items_own_code_when_a_named_field_shares_its_label() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-field-code-", Seed);
        Open(shell);
        var standard = shell.Named<CopyableValue>("CopyCode");
        var custom = NamedField(shell, Strings.TOTP);
        var search = (ISearchBarHost)shell.Shell;
        var item = search.Find("First", SearchScope.ThisVault).Single(row => row.Title == "First");
        Assert.True(await search.CopyAsync(item, SearchCopy.OneTimeCode).ConfigureAwait(true));
        shell.Settle();
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.True(standard.ShowsCheck);
        Assert.False(custom.ShowsCheck);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Copying_another_field_clears_a_queued_or_visible_check(bool visible) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-confirm-", Seed);
        Open(shell);
        var password = shell.Named<CopyableValue>("CopyPasswordValue");
        var username = shell.Named<CopyableValue>("CopyUsername");
        password.Copy();
        if (visible)
        {
            shell.Settle();
        }

        Assert.Equal(visible, password.ShowsCheck);
        username.Copy();
        shell.Settle();
        Assert.Equal(2, shell.Clipboard.SetCount);
        Assert.True(username.ShowsCheck);
        Assert.False(password.ShowsCheck);
    });
}
