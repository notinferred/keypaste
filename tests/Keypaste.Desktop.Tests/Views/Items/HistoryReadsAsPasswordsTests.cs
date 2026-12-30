using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// An item's history reads as its pane does: rows with the label at the left and the old value at the end, a masked one shown by its eye
/// until Hide, copied by its copy icon through the clearing clipboard, and Restore one quiet action under the chosen revision.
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

    private static void Copied(RenderedShell shell, int before, string message) =>
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > before; }, TimeSpan.FromSeconds(10), message);

    private static double Left(Control control, RenderedShell shell) => control.TranslatePoint(default, shell.Window)!.Value.X;

    /// <summary>Back to fields leaves no earlier version, its hidden note among it, in the rows the list keeps to use again.</summary>
    [Fact]
    public Task Closing_the_history_leaves_no_version_in_its_rows() => HeadlessSession.On(() =>
    {
        var github = new Model.EntryName(string.Empty, "github");
        using var shell = new RenderedShell("keypaste-history-left-", vault =>
        {
            foreach (var number in Enumerable.Range(1, 4))
            {
                vault.UpdateEntry(vault.Find(github)! with { Notes = $"note {number}" });
            }
        });
        var history = shell.OpenPane().History;
        history.ToggleCommand.Execute(null);
        shell.Settle();
        var drawn = shell.Named<ListBox>("Revisions").GetRealizedContainers().Cast<ListBoxItem>().ToList();
        Assert.True(drawn.Count >= 4 && drawn.All(row => row.DataContext is EntryRevisionRow), $"{drawn.Count} versions were drawn");

        history.ToggleCommand.Execute(null);
        shell.Settle();
        Assert.DoesNotContain(drawn, row => row.DataContext is EntryRevisionRow || row.Content is EntryRevisionRow);
    });

    [Fact]
    public Task A_revision_reads_as_label_and_value_rows_with_the_values_own_icons() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-rows-");
        var cell = shell.Open("revision").Cell;

        var form = shell.Named<StackPanel>("HistoryForm");
        var row = shell.Named<CopyableValue>("CopyRevisionPassword");
        Assert.True(row.Masked);
        Assert.Same(row, cell.FindAncestorOfType<CopyableValue>());
        Assert.Same(cell, row.RevealToggle!.Target);

        var field = row.FindAncestorOfType<FieldRow>()!;
        Assert.Contains("item-field", field.Classes);
        var label = field.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");
        Assert.Equal(Resources.Strings.Password, label.Text);
        Assert.True(Left(label, shell) + label.Bounds.Width <= Left(row, shell), "the label is not at the value's left");

        // Restore is the only other button about the chosen revision, and a quiet one; the rest are the password's eye and copy icon.
        var restore = shell.Named<Button>("RestoreRevision");
        Assert.Contains("ghost", restore.Classes);
        Assert.Equal(
            ["CopyButton", "RestoreRevision", "RevealToggle"],
            form.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.FindAncestorOfType<ListBox>() is null).Select(button => button.Name).Order(StringComparer.Ordinal));
    });

    [Fact]
    public Task The_old_password_shows_by_its_eye_until_Hide_and_never_by_a_pointer_or_a_press() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-show-");
        var cell = shell.Open("revision").Cell;
        var row = shell.Named<CopyableValue>("CopyRevisionPassword");
        shell.Window.Activate();

        shell.Hover(row);
        Assert.False(cell.IsRevealed, "resting the pointer on the old password showed it");
        shell.Tap(cell);
        Assert.False(cell.IsRevealed, "a click on the old password showed it");

        shell.Tap(row.RevealToggle!);
        Assert.True(cell.IsRevealed, "the eye did not show the old password");
        Assert.Equal(RenderedShell.Superseded, cell.Rendered);
        shell.Hover(shell.Named<Button>("RestoreRevision"));
        Assert.True(cell.IsRevealed, "the old password went when the pointer left, before Hide");

        row.RevealToggle!.Focus(NavigationMethod.Tab);
        Key(shell, PhysicalKey.Space);
        Assert.False(cell.IsRevealed);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task The_revision_copy_icon_works_through_the_mask_and_the_shortcut_while_revealed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-history-copy-");
        shell.Open("revision");
        var row = shell.Named<CopyableValue>("CopyRevisionPassword");

        shell.Hover(row);
        shell.Tap(row.CopyButton!);
        Copied(shell, 0, "the old password's copy icon copied nothing");
        Assert.Equal(RenderedShell.Superseded, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting);

        Assert.True(row.RevealToggle!.Focus(NavigationMethod.Tab));
        foreach (var modifiers in new[] { RawInputModifiers.Meta, RawInputModifiers.Control })
        {
            Key(shell, PhysicalKey.C, modifiers);
            Key(shell, PhysicalKey.X, modifiers);
        }

        Assert.Equal(1, shell.Clipboard.SetCount);
        Key(shell, PhysicalKey.Space);
        Assert.True(shell.Named<RevealedValue>("RevisionPassword").IsRevealed);
        Key(shell, PhysicalKey.C, _command);
        Copied(shell, 1, "Copy on the revealed revision copied nothing");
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

        Assert.Equal(RenderedShell.Superseded, shell.Session.Unlocked!.Find(new Model.EntryName(string.Empty, "github"))!.Password);
        Assert.IsType<EntriesViewModel>(shell.Shell.Content);
    });
}
