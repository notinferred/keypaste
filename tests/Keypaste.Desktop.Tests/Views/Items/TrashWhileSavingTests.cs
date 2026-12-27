using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;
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

    private static Border Scrim(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "TrashConfirmation");

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers also = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, also);
        shell.Window.KeyReleaseQwerty(key, also);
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
            Assert.Equal(["Cancel", "Deleting…"], shell.Named<StackPanel>("TrashConfirmationFoot").GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text));
            Assert.Equal("Deleting…", shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live")).Text);

            foreach (var (key, also) in new[] { (PhysicalKey.Tab, RawInputModifiers.None), (PhysicalKey.Tab, RawInputModifiers.Shift), (PhysicalKey.ArrowDown, RawInputModifiers.None), (PhysicalKey.ArrowRight, RawInputModifiers.None), (PhysicalKey.Enter, RawInputModifiers.None), (PhysicalKey.Space, RawInputModifiers.None) })
            {
                Press(shell, key, also);
                Assert.True(Scrim(shell).IsKeyboardFocusWithin, $"{also} {key} left the question for {shell.Window.FocusManager!.GetFocusedElement()}");
                Assert.Same(trash, shell.Shell.Content);
            }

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

    /// <summary>The button's words change while it works, and Cancel beside it stays where it was.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Cancel_stays_in_place_through_a_refused_save(bool empties) => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Ask(shell, empties);
        var cancel = shell.Named<Button>("CancelTrashConfirmation");
        var confirm = shell.Named<Button>("ConfirmTrashConfirmation");
        var file = new FileInfo(shell.Session.VaultPath!) { IsReadOnly = true };
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        shell.Settle();
        var before = (Place(cancel), Place(confirm));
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
            Assert.True(trash.IsErasing);
            Assert.Equal(before, (Place(cancel), Place(confirm)));
            var words = confirm.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible);
            Assert.Equal("Deleting…", words.Text);
            var left = confirm.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.Spinner>().Single().TranslatePoint(default, confirm)!.Value.X;
            var right = confirm.Bounds.Width - words.TranslatePoint(new Point(words.Bounds.Width, 0), confirm)!.Value.X;
            Assert.True(Math.Abs(left - right) <= 1, $"{left} before the spinner, {right} after the words");

            // A refused save waits between its attempts.
            using (new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5))
            {
                release.Set();
                holding.Finish();
                shell.Settle();
            }
        }
        finally
        {
            release.Set();
            file.IsReadOnly = false;
        }

        Assert.True(trash.HasError);
        Assert.Equal(before, (Place(cancel), Place(confirm)));

        Rect Place(Button button) => new(button.TranslatePoint(default, shell.Window)!.Value, button.Bounds.Size);
    });

    /// <summary>A key held down answers once: Return on a refused delete tries again, and Escape clears the search behind, only when pressed again.</summary>
    /// <param name="endsBeforeSeenFrom">The hold from which each save ends before the window's busy thread gets to wait for it; 3 for neither.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task A_held_key_answers_once(int endsBeforeSeenFrom) => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        shell.Shell.SearchBar.Text = "github";
        shell.Settle();
        var trash = Ask(shell, empties: false);
        var file = new FileInfo(shell.Session.VaultPath!) { IsReadOnly = true };
        var saves = 0;
        var started = 0;
        var hold = 1;
        trash.PropertyChanged += (_, e) => saves += e.PropertyName == nameof(TrashViewModel.IsErasing) && trash.IsErasing ? 1 : 0;
        shell.Session.WritingChanged += (_, _) =>
        {
            if (!shell.Session.IsWriting)
            {
                return;
            }

            started++;

            if (hold >= endsBeforeSeenFrom)
            {
                var save = (Task)typeof(AppVaultSession).GetField("_queuedWrites", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell.Session)!;
                Assert.True(save.Wait(_timeout, TestContext.Current.CancellationToken));
            }
        };

        try
        {
            // A refused save waits between its attempts.
            using var attempts = new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5);
            shell.Named<Button>("ConfirmTrashConfirmation").Focus(NavigationMethod.Tab);
            saves = 0;
            Hold(PhysicalKey.Enter);
            Assert.True(trash.HasError);
            Assert.Equal(1, saves);
            hold = 2;
            Hold(PhysicalKey.Enter);
            Assert.Equal(2, saves);
            Assert.Equal(2, started);
        }
        finally
        {
            file.IsReadOnly = false;
        }

        Hold(PhysicalKey.Escape);
        Assert.False(trash.IsConfirming);
        Assert.True(shell.Shell.SearchBar.HasSearch, "the Escape that closed the question cleared the search too");
        Hold(PhysicalKey.Escape);
        Assert.False(shell.Shell.SearchBar.HasSearch);

        void Hold(PhysicalKey key)
        {
            for (var repeat = 0; repeat < 20; repeat++)
            {
                shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
                shell.Settle();
            }

            shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            shell.Settle();
        }
    });

    /// <summary>The security key's dialog over a waiting question: Tab reaches its Cancel, and as it goes, before the save is refused or after, the question has the keyboard again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_security_key_dialog_hands_the_keyboard_back(bool goesFirst) => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Ask(shell, empties: false);
        var confirm = shell.Named<Button>("ConfirmTrashConfirmation");
        var dialog = shell.Named<SheetBox>("TouchDialog");
        var file = new FileInfo(shell.Session.VaultPath!) { IsReadOnly = true };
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
            Touch(true);

            for (var press = 0; press < 3; press++)
            {
                Press(shell, PhysicalKey.Tab);
                Assert.True(dialog.IsKeyboardFocusWithin, "Tab did not reach the security key's dialog, or left it");
            }

            if (goesFirst)
            {
                Touch(false);

                foreach (var key in new[] { PhysicalKey.Tab, PhysicalKey.ArrowDown, PhysicalKey.Tab })
                {
                    Press(shell, key);
                    Assert.True(Scrim(shell).IsKeyboardFocusWithin, $"{key} left the question for {shell.Window.FocusManager!.GetFocusedElement()}");
                    Assert.Same(trash, shell.Shell.Content);
                }
            }

            // A refused save waits between its attempts.
            using (new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5))
            {
                release.Set();
                holding.Finish();
                Assert.True(RenderedShell.RunUntil(trash.ConfirmPurgeCommand.ExecutionTask!, _timeout));
            }

            if (!goesFirst)
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog.IsKeyboardFocusWithin, "the question took the keyboard from the dialog over it");
                Touch(false);
            }
        }
        finally
        {
            release.Set();
            file.IsReadOnly = false;
        }

        shell.Settle();
        Assert.True(trash.HasError);
        Assert.True(confirm.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Press(shell, PhysicalKey.Escape);
        Assert.False(trash.IsConfirming);

        void Touch(bool waits)
        {
            typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.IsWaitingForTouch), BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell.Shell, waits);
            Dispatcher.UIThread.RunJobs();
        }
    });

    /// <summary>An agent's card over the window, asking for a value, while a delete waits and is refused: what is typed goes to the card alone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_agents_card_keeps_what_is_typed(bool opensFirst) => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Ask(shell, empties: false);
        var confirm = shell.Named<Button>("ConfirmTrashConfirmation");
        var file = new FileInfo(shell.Session.VaultPath!) { IsReadOnly = true };
        using var on = new AgentCardSample();
        var prompt = on.Card(on.AddWebhook());
        var card = new AgentCardWindow(prompt);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holding = shell.Session.WritingAsync(() =>
        {
            held.Set();
            release.Wait(_timeout, TestContext.Current.CancellationToken);
            return false;
        });
        Assert.True(held.Wait(_timeout, TestContext.Current.CancellationToken));
        var saves = 0;
        trash.PropertyChanged += (_, e) => saves += e.PropertyName == nameof(TrashViewModel.IsErasing) && trash.IsErasing ? 1 : 0;

        try
        {
            confirm.Focus(NavigationMethod.Tab);

            if (opensFirst)
            {
                Open();
                trash.ConfirmCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
            }
            else
            {
                Press(shell, PhysicalKey.Enter);
                Open();
            }

            Assert.True(trash.IsErasing);
            saves = 0;
            var value = card.FindControl<MaskedInput>("ValueInput")!;
            Assert.Null(card.FocusManager!.GetFocusedElement());
            PressCard(PhysicalKey.Tab);
            Assert.True(value.IsKeyboardFocusWithin);
            Type("one");
            Assert.Equal(3, value.MaskedLength);

            // A refused save waits between its attempts.
            using (new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5))
            {
                release.Set();
                holding.Finish();
                shell.Settle();
            }

            Assert.True(trash.HasError);
            Assert.True(value.IsKeyboardFocusWithin, "the question took the keyboard from the card");
            Type("two");
            Assert.Equal(6, value.MaskedLength);
            PressCard(PhysicalKey.Enter);
            Assert.Equal(0, saves);
            Assert.True(trash.IsConfirming);
        }
        finally
        {
            release.Set();
            file.IsReadOnly = false;
            card.Close();
        }

        WindowInput.ActivateFromAnotherApp(shell.Window);
        shell.Settle();
        Assert.True(confirm.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");

        void Open()
        {
            card.Show();
            WindowInput.PutInFront(card, shell.Window);
            Dispatcher.UIThread.RunJobs();
        }

        void Type(string text)
        {
            foreach (var typed in text)
            {
                card.KeyTextInput(typed.ToString());
            }

            Dispatcher.UIThread.RunJobs();
        }

        void PressCard(PhysicalKey key)
        {
            card.KeyPressQwerty(key, RawInputModifiers.None);
            card.KeyReleaseQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
    });

    /// <summary>However fast a save is refused, and however the keyboard got to the page behind meanwhile, it comes back to the button that had it.</summary>
    [Theory]
    [InlineData("nothing", false, 1)]
    [InlineData("nothing", false, 3)]
    [InlineData("nothing", true, 1)]
    [InlineData("nothing", true, 3)]
    [InlineData("Tab", true, 1)]
    [InlineData("the page took it", true, 1)]
    public Task A_save_refused_at_any_speed_gives_the_keyboard_back(string meanwhile, bool slow, int times) => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Ask(shell, empties: false);
        var confirm = shell.Named<Button>("ConfirmTrashConfirmation");
        var file = new FileInfo(shell.Session.VaultPath!) { IsReadOnly = true };
        using var release = new ManualResetEventSlim();
        confirm.Focus(NavigationMethod.Tab);

        try
        {
            for (var time = 0; time < times; time++)
            {
                release.Reset();
                using var held = new ManualResetEventSlim();
                var holding = slow
                    ? shell.Session.WritingAsync(() =>
                    {
                        held.Set();
                        release.Wait(_timeout, TestContext.Current.CancellationToken);
                        return false;
                    })
                    : null;
                Assert.True(!slow || held.Wait(_timeout, TestContext.Current.CancellationToken));

                // A refused save waits between its attempts.
                using var attempts = new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5);
                shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);

                if (meanwhile == "Tab")
                {
                    Press(shell, PhysicalKey.Tab);
                }
                else if (meanwhile == "the page took it")
                {
                    Assert.True(shell.Named<ListBox>("FootNav").ContainerFromIndex(0)!.Focus(NavigationMethod.Tab));
                }

                release.Set();
                holding?.Finish();
                shell.Settle();
                Assert.True(trash.HasError);
                Assert.True(confirm.IsFocused, $"time {time + 1}: the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
            }
        }
        finally
        {
            release.Set();
            file.IsReadOnly = false;
        }

        Press(shell, PhysicalKey.Tab);
        Assert.True(shell.Named<Button>("CancelTrashConfirmation").IsFocused, "Tab left the question");
        Press(shell, PhysicalKey.Escape);
        Assert.False(trash.IsConfirming, "Escape no longer closes the question");
    });
}
