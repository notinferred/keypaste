using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A Details mark's choice always shows what the item holds: a choice whose write fails goes back to the stored mark, and the failure is said.</summary>
[Trait("Level", "UI")]
public sealed class DetailsMarksViewTests
{
    [Theory]
    [InlineData("ChecksChoice")]
    [InlineData("BrowserFillChoice")]
    public Task A_choice_whose_write_fails_shows_the_stored_mark_and_says_why(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-marks-fail-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var choice = shell.Named<ComboBox>(name);
        Assert.False(((ItemMarkChoice)choice.SelectedItem!).Marked);

        // Another program saves the file once the pane is open, so the save the choice starts is refused, as it is whenever the file changed
        // under the app, and nothing is written.
        ForeignEdit.InFile(Path.Combine(shell.Home, "vault.kdbx"), RenderedShell.Master, database => database.RootGroup.Notes = "changed elsewhere");

        choice.SelectedIndex = 1;
        Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                return entries.Error is { Length: > 0 } && !entries.Detail!.IsSaving;
            },
            TimeSpan.FromSeconds(10),
            "the failed write said nothing");
        RenderedShell.Drain();

        // The choice shows the mark the open vault holds, which the refused save may have left in it unwritten, and the item's row agrees.
        var held = shell.Shell.Account.Vaults[0].Session.Unlocked!.ReadExclusions(entries.Detail!.Name)!;
        var marked = name == "ChecksChoice" ? held.LeftOutOfChecks : held.HiddenFromBrowsers;
        Assert.Equal(marked, ((ItemMarkChoice)choice.SelectedItem!).Marked);
        Assert.Equal(marked ? 1 : 0, choice.SelectedIndex);
        Assert.Equal(held, entries.Detail.Exclusions);
        Assert.Contains(
            shell.Named<ToastBox>("EntriesError").GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == entries.Error);
    });
}
