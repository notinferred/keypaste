using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// An item reads as Passwords on a Mac does, driven as a person drives it in the real shell: quiet actions at the pane's top
/// right, rows whose only buttons are each value's copy and reveal icons, Security's verdict as a card, and each field edited in place.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemReadsAsPasswordsTests
{
    private const string _weak = "hunter2";

    private static readonly RawInputModifiers _command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static IEnumerable<T> Shown<T>(RenderedShell shell)
        where T : Control =>
        shell.Window.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);

    private static EntriesViewModel Open(RenderedShell shell, string title)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == title);
        RenderedShell.Drain();
        return entries;
    }

    private static void Key(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    private static void Copied(RenderedShell shell, int before, string message) =>
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > before; }, TimeSpan.FromSeconds(10), message);

    /// <summary>
    /// The pane's actions are at its header's right: Edit, a word button, then Share, the star and ⋯, quiet icons; its rows hold only values and each
    /// value's own icons, then one quiet Add field row; never a filled accent.
    /// </summary>
    [Fact]
    public Task The_pane_keeps_its_actions_in_a_quiet_toolbar_and_its_rows_hold_only_values_and_their_icons() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-toolbar-");
        Open(shell, "github");

        var toolbar = shell.Named<StackPanel>("ItemToolbar");
        Assert.Equal(["EditItem", "ShareItem", "FavoriteItem", "EntryMenu"], toolbar.Children.OfType<Button>().Where(button => button.IsVisible).Select(button => button.Name));
        Assert.All(toolbar.Children.OfType<Button>().Where(button => button.IsVisible && button.Name != "EditItem"), button => Assert.Contains("capsule", button.Classes));
        Assert.DoesNotContain(Shown<Button>(shell), button => button.Classes.Contains("primary"));

        var fields = shell.Named<Border>("ItemFields");
        var add = shell.Named<Button>("AddEditedField");
        var note = shell.Named<Button>("AddItemNote");
        Assert.Same(add.GetVisualParent(), note.GetVisualParent());
        Assert.All(new[] { add, note }, button =>
        {
            Assert.True(button.IsEffectivelyVisible);
            Assert.Contains("field-add", button.Classes);
            Assert.DoesNotContain("primary", button.Classes);
        });
        Assert.All(
            fields.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button != add && button != note),
            button => Assert.NotNull(button.FindAncestorOfType<CopyableValue>()));
        Assert.All(
            fields.GetVisualDescendants().OfType<KpIcon>().Where(icon => icon.IsEffectivelyVisible && !add.IsVisualAncestorOf(icon) && !note.IsVisualAncestorOf(icon)),
            icon => Assert.NotNull(icon.FindAncestorOfType<CopyableValue>()));
        Assert.All(Shown<RevealButton>(shell), eye => Assert.NotNull(eye.FindAncestorOfType<CopyableValue>()));
    });

    /// <summary>
    /// The star and Share act from the header; Edit fields… in the Item menu opens Edit, as the header's Edit does, with the caret in the first row,
    /// and Esc restores it.
    /// </summary>
    [Fact]
    public Task The_toolbar_and_the_Item_menu_reach_favorite_share_and_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-actions-");
        var entries = Open(shell, "github");

        shell.Tap(shell.Named<Button>("FavoriteItem"));
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsFavorite);
        Assert.Contains("favorite", shell.Named<Button>("FavoriteItem").Classes);

        var edit = shell.Commands.Menus.Single(menu => menu.Header == "Item").Entries.OfType<AppCommand>().Single(command => command.Header == "Edit fields…");
        Assert.True(edit.CanRun());
        edit.Run();
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsEditing, "Edit fields… did not open Edit");
        Assert.True(shell.Named<UsernameBox>("DraftUsername").IsKeyboardFocusWithin, "the caret did not start in the first row");
        Key(shell, PhysicalKey.Escape);
        Assert.False(entries.Detail!.IsEditing);

        shell.Tap(shell.Named<Button>("ShareItem"));
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasShare);
    });

    /// <summary>
    /// Return on the password's copy icon and Copy copy it through the clipboard that clears itself, Shift Copy the username, and a
    /// value is never put on the clipboard by Space on its eye, which shows it instead.
    /// </summary>
    [Fact]
    public Task The_keyboard_copies_from_the_pane_and_the_eye_only_shows() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-keys-");
        Open(shell, "github");
        var password = shell.Named<CopyableValue>("CopyPasswordValue");
        var cell = shell.Named<RevealedValue>("CurrentPassword");

        password.RevealToggle!.Focus(NavigationMethod.Tab);
        Key(shell, PhysicalKey.Space);
        Assert.True(cell.IsRevealed);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Key(shell, PhysicalKey.Space);
        Assert.False(cell.IsRevealed);

        password.CopyButton!.Focus(NavigationMethod.Tab);
        Key(shell, PhysicalKey.Enter);
        Copied(shell, 0, "Return on the password's copy icon copied nothing");
        Assert.Equal(RenderedShell.Current, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting);

        Key(shell, PhysicalKey.C, _command | RawInputModifiers.Shift);
        Copied(shell, 1, "Shift Copy in the pane copied nothing");
        Assert.Equal("me", shell.Clipboard.Content);

        Key(shell, PhysicalKey.C, _command);
        Copied(shell, 2, "Copy in the pane copied nothing");
        Assert.Equal(RenderedShell.Current, shell.Clipboard.Content);
        Assert.False(cell.IsRevealed);
    });

    /// <summary>The pane's right-click menu holds the item's copies, then the ⋯ menu's rows, and no editing rows.</summary>
    [Fact]
    public Task The_panes_context_menu_copies_and_holds_the_item_menus_rows() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-context-");
        var entries = Open(shell, "github");

        var menu = Assert.IsAssignableFrom<IReadOnlyList<AppMenuEntry>>(shell.Commands.ContextMenu(entries.Detail!));
        var headers = menu.OfType<AppCommand>().Select(command => command.Header).ToList();
        Assert.Contains("Copy website", headers);
        Assert.Contains("Copy password", headers);
        Assert.DoesNotContain("Share…", headers);
        Assert.Contains("Copy reference", headers);
        Assert.DoesNotContain("Edit fields…", headers);
        Assert.All(menu.OfType<AppCommand>().Where(command => command.Header is "Copy website" or "Copy password"), command => Assert.True(command.CanRun(), $"{command.Header} is off"));
    });

    /// <summary>
    /// A field edited in place is kept as one revision and the edit ends; Esc ends it untouched, without asking, since restoring loses nothing the
    /// item holds; and a keep writes only that field, the password never read and written back.
    /// </summary>
    [Fact]
    public Task Editing_in_place_keeps_and_Esc_restores_without_asking() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-sheet-");
        var entries = Open(shell, "github");

        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        entries.Detail.NewNotes.Replace("typed then dropped");
        Key(shell, PhysicalKey.Escape);
        Assert.False(shell.Shell.HasDiscardPrompt, "Esc asked before restoring the field");
        Assert.False(entries.Detail!.IsEditing);
        Assert.False(shell.Named<Control>("NotesEditor").IsEffectivelyVisible);
        Assert.Equal(string.Empty, shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"))!.Notes);

        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        entries.Detail.NewNotes.Replace("two-factor on");
        entries.Detail.SaveCommand.Press();
        shell.Settle();
        Assert.False(entries.Detail!.IsEditing, $"the field stayed in its edit after the keep: {entries.Error}");
        Assert.Equal("two-factor on", shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"))!.Notes);

        // The password, untouched, was carried across, never read and written back.
        Assert.Equal(RenderedShell.Current, shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"))!.Password);
    });

    /// <summary>The usernames the vault uses show in a list under the username being edited as one types, never as grey text after the caret.</summary>
    [Fact]
    public Task Edits_username_lists_its_matches_under_the_row_as_one_types() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-username-", vault => vault.AddEntry(new VaultEntry { Title = "gitlab", Username = "maya.ortiz", Password = "SENTINEL-GITLAB-4f1a" }));
        var entries = Open(shell, "github");
        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        var username = shell.Named<UsernameBox>("DraftUsername");
        var box = username.GetVisualDescendants().OfType<TextBox>().First();
        box.Focus(NavigationMethod.Tab);
        box.SelectAll();
        RenderedShell.Drain();

        shell.Window.KeyTextInput("may");
        RenderedShell.Drain();

        Assert.True(username.IsDropDownOpen, "no list of matches opened under the username");
        Assert.Null(username.CompletionShown);
    });

    /// <summary>A keep another program's change stopped says why in the Items banner, and keeps the field's edit and what was typed.</summary>
    [Fact]
    public Task A_refused_save_says_why_and_keeps_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-conflict-");
        var entries = Open(shell, "github");
        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        entries.Detail.NewNotes.Replace("mine");

        using (var other = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.True(other.UpdateEntry(other.Find(new EntryName(string.Empty, "github"))! with { Username = "theirs" }));
            other.Save();
        }

        entries.Detail.SaveCommand.Press();
        shell.Settle();

        var error = shell.Named<ToastBox>("EntriesError");
        Assert.True(error.IsEffectivelyVisible, "the refusal was not said");
        Assert.Contains(error.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("changed this vault", StringComparison.Ordinal) == true);
        Assert.True(entries.Detail.IsEditing, "the refused keep ended the edit");
        Assert.True(shell.Named<Control>("NotesEditor").IsEffectivelyVisible);
        Assert.True(entries.Detail.NewNotes.Holds("mine"), "the refused save lost the notes typed");
    });

    /// <summary>Security's verdict on the password is one line under the fields, weak or strong, never by value, and Change password… edits the password with the generator open.</summary>
    [Fact]
    public Task Security_says_a_password_is_weak_or_strong_in_one_line_with_one_action() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-passwords-security-", vault => vault.AddEntry(new VaultEntry { Title = "forum", Username = "me", Password = _weak }));
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var entries = Open(shell, "forum");

        Assert.True(shell.Named<Grid>("SecurityCard").IsEffectivelyVisible, "a weak password has no health line");
        Assert.Equal("Weak password", shell.Named<TextBlock>("SecurityTitle").Text);
        AutomationSurface.AssertNothingExposes(shell.Window, _weak);

        entries = Open(shell, "github");
        Assert.Equal("Strong password", shell.Named<TextBlock>("SecurityTitle").Text);

        shell.Tap(shell.Named<Button>("ChangePassword"));
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsEditing);
        Assert.Same(entries.Detail.NewPassword, entries.Detail.GeneratorPopover?.Target);
    });
}
