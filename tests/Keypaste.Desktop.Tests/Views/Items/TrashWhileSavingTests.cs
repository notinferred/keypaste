using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Delete forever and Empty Trash, once confirmed: the sheet waits for the save, since closing it would look like the items stay.</summary>
[Trait("Level", "UI")]
public sealed class TrashWhileSavingTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    private static RenderedShell WithTrash() => new("keypaste-trash-saving-", vault =>
    {
        foreach (var title in new[] { "one", "two", "three" })
        {
            vault.AddEntry(new VaultEntry { Title = title, Password = RenderedShell.Current });
            vault.RemoveEntry(new EntryName(string.Empty, title));
        }
    });

    private static TrashViewModel Ask(RenderedShell shell, bool empties)
    {
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows[0];
        shell.Settle();
        shell.Tap(shell.Named<Button>(empties ? "EmptyButton" : "PurgeButton"));
        Assert.True(trash.IsConfirming);
        return trash;
    }

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    // The sidebar's first foot row, Security, which the sheet's scrim covers.
    private static void ClickPlace(RenderedShell shell)
    {
        var place = shell.Named<ListBox>("FootNav").ContainerFromIndex(0)!;
        var at = place.TranslatePoint(new Point(40, place.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(at, MouseButton.Left);
        shell.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_confirmed_question_stays_until_its_save_ends(bool empties) => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        shell.Shell.SearchBar.Text = "github";
        shell.Settle();
        var trash = Ask(shell, empties);
        Assert.True(shell.Shell.SearchBar.HasSearch);
        var cancel = shell.Named<Button>("CancelTrashConfirmation");
        var confirm = shell.Named<Button>("ConfirmTrashConfirmation");
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holding = shell.Session.WritingAsync(() =>
        {
            held.Set();
            release.Wait(_timeout, TestContext.Current.CancellationToken);
            return false;
        });
        Assert.True(held.Wait(_timeout, TestContext.Current.CancellationToken));

        try
        {
            confirm.Focus(NavigationMethod.Tab);
            Press(shell, PhysicalKey.Enter);

            Assert.False(confirm.IsEffectivelyEnabled, "the delete button still works");
            Assert.False(cancel.IsEffectivelyEnabled, "Cancel still works");
            Assert.False(trash.CancelConfirmCommand.CanExecute(null));
            Press(shell, PhysicalKey.Escape);
            Assert.True(trash.IsConfirming, "Escape closed the question while its items were being erased");
            Assert.True(shell.Shell.SearchBar.HasSearch, "Escape cleared the search behind the question");
            ClickPlace(shell);
            Assert.Same(trash, shell.Shell.Content);
            Assert.Equal(3, trash.Rows.Count);
        }
        finally
        {
            release.Set();
            holding.Finish();
        }

        shell.Settle();
        Assert.False(trash.IsConfirming);
        Assert.Equal(empties ? 0 : 2, trash.Rows.Count);
        ClickPlace(shell);
        Assert.NotSame(trash, shell.Shell.Content);
    });

    /// <summary>A vault file marked read-only refuses the save: the question stays, says why and takes the answer again from the same button.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public Task A_refused_save_gives_the_keyboard_back(bool empties, bool byKeyboard) => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Ask(shell, empties);
        var confirm = shell.Named<Button>("ConfirmTrashConfirmation");
        var file = new FileInfo(shell.Session.VaultPath!) { IsReadOnly = true };

        try
        {
            // A refused save waits between its attempts.
            using (new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5))
            {
                if (byKeyboard)
                {
                    confirm.Focus(NavigationMethod.Tab);
                    Press(shell, PhysicalKey.Enter);
                    shell.Settle();
                }
                else
                {
                    shell.Tap(confirm);
                }
            }
        }
        finally
        {
            file.IsReadOnly = false;
        }

        Assert.True(trash.IsConfirming);
        Assert.Equal(3, trash.Rows.Count);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<ToastBox>(), box => box.IsEffectivelyVisible && box.Message == trash.Error);
        Assert.True(confirm.IsFocused, "the keyboard is not back on the delete button");
        Assert.Equal(byKeyboard, confirm.Classes.Contains(":focus-visible"));

        Press(shell, PhysicalKey.Escape);
        Assert.False(trash.IsConfirming, "Escape no longer closes the question");
    });
}
