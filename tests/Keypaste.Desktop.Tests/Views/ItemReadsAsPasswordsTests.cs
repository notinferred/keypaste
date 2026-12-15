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
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// An item reads as Passwords on a Mac does, driven as a person drives it in the real shell: quiet actions at the pane's top
/// right, cards of rows whose only buttons are each value's copy and reveal icons, Security's verdict as a card, and Edit in place in the pane.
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

    /// <summary>The pane's actions are quiet buttons at its top right, and the rows of its first card hold only values and each value's own icons, never a filled accent.</summary>
    [Fact]
    public Task The_pane_keeps_its_actions_in_a_quiet_toolbar_and_its_rows_hold_only_values_and_their_icons() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-toolbar-");
        Open(shell, "github");

        var toolbar = shell.Named<StackPanel>("ItemToolbar");
        Assert.Equal(["FavoriteItem", "ShareItem", "EditItem", "EntryMenu"], toolbar.Children.OfType<Button>().Where(button => button.IsVisible).Select(button => button.Name));
        Assert.All(toolbar.Children.OfType<Button>(), button => Assert.Contains("capsule", button.Classes));
        Assert.DoesNotContain(Shown<Button>(shell), button => button.Classes.Contains("primary"));

        var fields = shell.Named<Border>("ItemFields");
        Assert.All(
            fields.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible),
            button => Assert.NotNull(button.FindAncestorOfType<CopyableValue>()));
        Assert.All(
            fields.GetVisualDescendants().OfType<KpIcon>().Where(icon => icon.IsEffectivelyVisible),
            icon => Assert.NotNull(icon.FindAncestorOfType<CopyableValue>()));
        Assert.All(Shown<RevealButton>(shell), eye => Assert.NotNull(eye.FindAncestorOfType<CopyableValue>()));
    });

    /// <summary>The star and Share act from the toolbar, and Edit turns the pane into its editor with the caret in the title, as Edit fields… in the Item menu does.</summary>
    [Fact]
    public Task The_toolbar_and_the_Item_menu_reach_favorite_share_and_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-actions-");
        var entries = Open(shell, "github");

        shell.Tap(shell.Named<Button>("FavoriteItem"));
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsFavorite);
        Assert.Contains("favorite", shell.Named<Button>("FavoriteItem").Classes);

        shell.Tap(shell.Named<Button>("EditItem"));
        RenderedShell.Drain();
        Assert.True(shell.Named<Border>("ItemEdit").IsEffectivelyVisible, "Edit did not turn the pane into its editor");
        Assert.True(shell.Named<TextBox>("DraftTitle").IsFocused, "the caret did not start in the title");
        shell.Tap(shell.Named<Button>("CancelEdit"));
        RenderedShell.Drain();
        Assert.False(entries.Detail!.IsEditing);

        var edit = shell.Commands.Menus.Single(menu => menu.Header == "Item").Entries.OfType<AppCommand>().Single(command => command.Header == "Edit fields…");
        Assert.True(edit.CanRun());
        edit.Run();
        RenderedShell.Drain();
        Assert.True(shell.Named<Border>("ItemEdit").IsEffectivelyVisible, "Edit fields… did not open the editor");
        Assert.False(edit.CanRun(), "Edit fields… is offered while the item is already edited");
        entries.Detail!.CancelCommand.Press();
        RenderedShell.Drain();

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

    /// <summary>The pane's own context menu holds what its rows' clicks do and the website's Open, so the website opens without a link icon.</summary>
    [Fact]
    public Task The_panes_context_menu_copies_and_opens_the_website() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-context-");
        var entries = Open(shell, "github");

        var menu = Assert.IsAssignableFrom<IReadOnlyList<AppMenuEntry>>(shell.Commands.ContextMenu(entries.Detail!));
        var headers = menu.OfType<AppCommand>().Select(command => command.Header).ToList();
        Assert.Contains("Copy website", headers);
        Assert.Contains("Open website", headers);
        Assert.Contains("Copy password", headers);
        Assert.Contains("Edit fields…", headers);
        Assert.All(menu.OfType<AppCommand>().Where(command => command.Header is "Copy website" or "Open website"), command => Assert.True(command.CanRun(), $"{command.Header} is off"));
    });

    /// <summary>Editing in place saves the whole item as one revision and ends, Cancel ends it untouched, and Escape asks before dropping what was typed.</summary>
    [Fact]
    public Task Editing_in_place_saves_cancels_and_asks_before_dropping_a_draft() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-sheet-");
        var entries = Open(shell, "github");

        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("CancelEdit"));
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasDiscardPrompt, "Cancel asked about an edit that changed nothing");
        Assert.False(shell.Named<Border>("ItemEdit").IsEffectivelyVisible);

        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        shell.Named<TextBox>("DraftNotes").Text = "two-factor on";
        Key(shell, PhysicalKey.Escape);
        Assert.True(shell.Shell.HasDiscardPrompt, "Escape dropped a draft without asking");
        shell.Shell.KeepDraftCommand.Press();
        RenderedShell.Drain();
        Assert.Equal("two-factor on", entries.Detail!.DraftNotes);

        shell.Tap(shell.Named<Button>("SaveEdit"));
        RenderedShell.Drain();
        Assert.False(entries.Detail!.IsEditing, $"the pane stayed in its editor after Save: {entries.Error}");
        Assert.Equal("two-factor on", shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"))!.Notes);

        // The password, untouched in the editor, was carried across, never read and written back.
        Assert.Equal(RenderedShell.Current, shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"))!.Password);
    });

    /// <summary>The usernames the vault uses show in a list under Edit's username as one types, never as grey text after the caret.</summary>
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

    /// <summary>A save another program's change stopped says why in the Items banner, and keeps the editor and what was typed.</summary>
    [Fact]
    public Task A_refused_save_says_why_and_keeps_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-passwords-conflict-");
        var entries = Open(shell, "github");
        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        shell.Named<TextBox>("DraftNotes").Text = "mine";

        using (var other = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.True(other.UpdateEntry(other.Find(new EntryName(string.Empty, "github"))! with { Username = "theirs" }));
            other.Save();
        }

        shell.Tap(shell.Named<Button>("SaveEdit"));
        RenderedShell.Drain();

        var error = shell.Named<Border>("EntriesError");
        Assert.True(error.IsEffectivelyVisible, "the refusal was not said");
        Assert.Contains(error.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("changed this vault", StringComparison.Ordinal) == true);
        Assert.True(shell.Named<Border>("ItemEdit").IsEffectivelyVisible);
        Assert.Equal("mine", shell.Named<TextBox>("DraftNotes").Text);
    });

    /// <summary>Security's verdict on the password is a card under the fields, weak or strong, never by value, and Change password… opens Edit with the generator.</summary>
    [Fact]
    public Task Security_says_a_password_is_weak_or_strong_in_a_card_with_one_action() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-passwords-security-", vault => vault.AddEntry(new VaultEntry { Title = "forum", Username = "me", Password = _weak }));
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var entries = Open(shell, "forum");

        Assert.True(shell.Named<Border>("SecurityCard").IsEffectivelyVisible, "a weak password has no card");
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
