using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>
/// An item's history reads as its pane does (founder, 2026-11-29): rows with the label at the left and the old value at the end, a masked one shown
/// while the pointer rests on it or by Space, copied by a click or Copy through the clipboard that clears itself, with no Reveal or Copy button,
/// and Restore one quiet action under the chosen revision.
/// </summary>
[Trait("Level", "UI")]
public sealed class HistoryReadsAsPasswordsTests
{
    private static readonly RawInputModifiers _command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Key(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    private static bool Copied(RenderedShell shell, int before) =>
        SpinWait.SpinUntil(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > before; }, TimeSpan.FromSeconds(10));

    private static double Left(Control control, RenderedShell shell) => control.TranslatePoint(default, shell.Window)!.Value.X;

    [Fact]
    public Task A_revision_reads_as_label_and_value_rows_with_no_reveal_or_copy_button() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-rows-");
        var cell = shell.Open("revision").Cell;

        var form = shell.Named<StackPanel>("HistoryForm");
        Assert.DoesNotContain(form.GetVisualDescendants().OfType<RevealButton>(), toggle => toggle.IsEffectivelyVisible);

        var row = shell.Named<PressToCopy>("CopyRevisionPassword");
        Assert.True(row.RevealsOnHover);
        Assert.Contains("quiet", row.Classes);
        Assert.Same(row, cell.FindAncestorOfType<PressToCopy>());

        var field = row.FindAncestorOfType<FieldRow>()!;
        Assert.Contains("item-field", field.Classes);
        var label = field.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");
        Assert.Equal(Resources.Strings.Password, label.Text);
        Assert.True(Left(label, shell) + label.Bounds.Width <= Left(row, shell), "the label is not at the value's left");

        // Restore is the only other button about the chosen revision, and a quiet one.
        var restore = shell.Named<Button>("RestoreRevision");
        Assert.Contains("ghost", restore.Classes);
        Assert.Equal(
            [row, restore],
            form.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.FindAncestorOfType<ListBox>() is null).OrderBy(button => button.Name));
    });

    [Fact]
    public Task The_old_password_shows_while_pointed_at_or_by_Space_and_never_by_a_press() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-show-");
        var cell = shell.Open("revision").Cell;
        var row = shell.Named<PressToCopy>("CopyRevisionPassword");

        shell.Hover(row);
        Assert.True(cell.IsRevealed, "resting the pointer on the old password did not show it");
        Assert.Equal(RenderedShell.Superseded, cell.Rendered);
        shell.Hover(shell.Named<Button>("RestoreRevision"));
        Assert.False(cell.IsRevealed, "the old password stayed when the pointer left");

        row.Focus(NavigationMethod.Tab);
        Key(shell, PhysicalKey.Space);
        Assert.True(cell.IsRevealed);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Key(shell, PhysicalKey.Space);
        Assert.False(cell.IsRevealed);
    });

    [Fact]
    public Task A_click_or_Copy_copies_the_old_password_through_the_clipboard_that_clears_itself() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-copy-");
        shell.Open("revision");
        var row = shell.Named<PressToCopy>("CopyRevisionPassword");

        shell.Tap(row);
        Assert.True(Copied(shell, 0), "a click on the old password copied nothing");
        Assert.Equal(RenderedShell.Superseded, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting);

        // Copy on the revision's row copies what the row shows, never the item's password now.
        row.Focus(NavigationMethod.Tab);
        Key(shell, PhysicalKey.C, _command);
        Assert.True(Copied(shell, 1), "Copy on the old password copied nothing");
        Assert.Equal(RenderedShell.Superseded, shell.Clipboard.Content);
    });

    [Fact]
    public Task Restore_puts_the_chosen_revision_back() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-restore-");
        shell.Open("revision");
        shell.Named<Button>("RestoreRevision").BringIntoView();
        RenderedShell.Drain();

        shell.Tap(shell.Named<Button>("RestoreRevision"));
        RenderedShell.Drain();

        Assert.Equal(RenderedShell.Superseded, shell.Session.Unlocked!.Find(new Core.EntryName(string.Empty, "github"))!.Password);
        Assert.IsType<EntriesViewModel>(shell.Shell.Content);
    });
}
