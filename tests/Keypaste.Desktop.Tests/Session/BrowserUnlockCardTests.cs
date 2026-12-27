using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// What a paired browser asks of a locked vault is unlocked where every request's is: in keypaste's window while that is the one in use, on the
/// card over the browser otherwise, which gives the browser the keyboard back (THREATS.md T-7, T-69). New login needs the window, which
/// comes up over the browser without the keyboard.
/// </summary>
[Trait("Level", "UI")]
public sealed class BrowserUnlockCardTests
{
    private const int _browser = 7;

    /// <summary>Where keypaste's window is as the browser asks.</summary>
    public enum MainWindow
    {
        InUse,
        Behind,
        Hidden,
        NotStarted,
    }

    /// <summary>What a vault needs that the card, which asks for a password alone, can't take.</summary>
    public enum Needs
    {
        Nothing,
        YubiKey,
        LostKeyFile,
        NeverOpenedHere,
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(MainWindow.InUse)]
    [InlineData(MainWindow.Behind)]
    [InlineData(MainWindow.Hidden)]
    [InlineData(MainWindow.NotStarted)]
    public Task A_browsers_request_is_unlocked_on_the_card_unless_the_window_is_in_use(MainWindow window) => With(window, async running =>
    {
        var token = await running.AskAsync();
        var card = running.App.UnlockCard;

        if (window == MainWindow.InUse)
        {
            Assert.Null(card);
            Assert.False(running.Form.IsAsleep);
            Assert.Equal(running.Vault, running.Form.SelectedPath);
            return;
        }

        Assert.NotNull(card);
        Assert.False(running.Main.IsActive, "the browser's request brought keypaste's window forward");
        Assert.Equal(window == MainWindow.Behind, running.Main.IsVisible);
        Assert.Contains("laptop asked to fill github.com.", Words(card));

        running.Clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => card.IsArmed);
        WindowInput.Type(card, TempVault.Password);
        WindowInput.Enter(card);
        await Until(() => running.Root is ShellView);

        Assert.Equal(UnlockWaitState.Unlocked, running.App.WaitingList!.StateOf(token));
        Assert.Null(running.App.UnlockCard);
        Assert.Equal(_browser, running.Keyboard.GivenTo);
        Assert.False(running.Main.IsActive);
        Assert.Equal(0, running.Hidden);
    });

    /// <summary>What the lock before the card's unlock lost is still named when the person comes back to the window, however late.</summary>
    [Theory]
    [InlineData(MainWindow.Behind)]
    [InlineData(MainWindow.Hidden)]
    public Task A_change_lost_at_a_lock_is_named_once_the_window_is_in_front(MainWindow window) => With(window, async running =>
    {
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        NewItemForm.Open(running.Shell.EntriesInView!, "typed-title");
        await running.LockAsync();
        await running.UnlockOnCardAsync();
        await Until(() => running.Shell.Toasts.Lost.Any(DroppedEditTests.IsNewItemNotice));

        // The window's own notices keep the system's time.
        await Task.Delay(ToastStack.DurationOf(Strings.NewItemNotSavedAtLock) + TimeSpan.FromSeconds(1), Token);
        WindowInput.Drain();
        Assert.False(running.Main.IsActive);

        running.ToFront();
        Assert.Single(running.Shell.Toasts.Lost, DroppedEditTests.IsNewItemNotice);
    });

    /// <summary>A lock before the notice was seen leaves it, with its Open item, for the unlock after, and once answered it is not said again.</summary>
    [Fact]
    public Task A_change_lost_at_a_lock_outlasts_another_lock_before_it_is_seen() => With(MainWindow.Hidden, async running =>
    {
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        DroppedEditTests.Draft(running.Shell, running.Shell.Anchor);
        await running.LockAsync();
        await running.UnlockOnCardAsync();
        await Until(() => running.Shell.Toasts.Lost.Any(DroppedEditTests.IsNotice));

        await running.LockAsync();
        await running.UnlockOnCardAsync(pair: false);
        await Until(() => running.Shell.Toasts.Lost.Any(DroppedEditTests.IsNotice));

        running.ToFront();
        Assert.Single(running.Shell.Toasts.Lost, DroppedEditTests.IsNotice).ActCommand.Press();
        WindowInput.Drain();
        Assert.Equal("example", running.Shell.EntriesInView!.Detail!.Title);

        await running.LockAsync();
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        WindowInput.Drain();
        Assert.DoesNotContain(running.Shell.Toasts.Lost, DroppedEditTests.IsNotice);
    });

    /// <summary>Each change a lock lost is named with its own vault open, in its turn, and none before that vault's unlock.</summary>
    [Fact]
    public Task Every_change_lost_across_vaults_is_named_while_its_vault_is_open() => With(MainWindow.Behind, async running =>
    {
        var acme = await running.AddLockedAsync();
        var first = running.Shell.Anchor;
        Open();
        using var held = LockDuringASaveTests.Held.At(first.Unlocked!, "writing");
        var saving = first.WriteAsync(vault => vault.AddTag(new EntryName(string.Empty, "example"), "first"), added => added);
        held.WaitUntilReached();
        // Behind a change held as its bytes are made: the held file keeps every other from being written, and an import begun before the lock is saved.
        using var alsoHeld = LockDuringASaveTests.Held.At(acme.Session.Unlocked!, "making");
        var alsoSaving = acme.Session.WriteAsync(vault => vault.AddTag(new EntryName(string.Empty, "example"), "first"), added => added);
        alsoHeld.WaitUntilReached();
        Import(first, "one.csv");
        Import(first, "two.csv");
        Import(acme.Session, "three.csv");
        var locking = running.App.Vaults!.LockAllAsync(VaultLockReason.Manual);
        // Draining the window waits for the held save, which the lock screen must not.
        await Eventually.HoldsAsync(
            () =>
            {
                Dispatcher.UIThread.RunJobs();
                return running.Root is UnlockView;
            },
            TimeSpan.FromSeconds(10),
            "the lock screen waited for the save");
        held.Release();
        alsoHeld.Release();
        await locking;
        await Task.WhenAll(saving, alsoSaving);

        await running.UnlockOnCardAsync();
        await SaysAsync("one.csv");
        Open();
        running.ToFront();
        Close();
        await SaysAsync("two.csv");
        Close();
        await SaysAsync("three.csv");

        // Its vault locks alone, and takes it away until its next unlock.
        running.App.Vaults.LockAlone(acme);
        await Until(() => running.Shell.Toasts.Lost.Count == 0);
        Open();
        await SaysAsync("three.csv");
        Close();
        Assert.Empty(running.Shell.Toasts.Lost);

        void Close() => Assert.Single(running.Shell.Toasts.Lost).CloseCommand.Press();

        void Open()
        {
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, acme.Session.TryUnlock(running.PathOf("acme"), master.Value));
            running.Shell.UnlockedElsewhere(acme.Session);
            WindowInput.Drain();
        }

        static void Import(AppVaultSession session, string file) => _ = session.WriteWholeAsync(
            (vault, save) =>
            {
                save(vault);
                return true;
            },
            DroppedEdit.Import(session.Identity, file));

        Task SaysAsync(string file) => Until(() => running.Root is ShellView
            && running.Shell.Toasts.Lost is [var notice] && notice.Message == UseText.ImportNotSavedAtLock(file));
    });

    /// <summary>What a terminal saves behind the browser comes and goes as ever, and leaves the lost change's notice in view with all its time.</summary>
    [Theory]
    [InlineData(12)]
    [InlineData(20)]
    public Task Terminal_saves_behind_the_browser_leave_the_lost_change_in_view(int saves) => With(MainWindow.Behind, async running =>
    {
        var acme = await running.AddLockedAsync();
        NewItemForm.Open(running.Shell.EntriesInView!, "typed-title");
        await running.LockAsync();
        await running.UnlockOnCardAsync();
        await Until(() => running.Shell.Toasts.Lost.Any(DroppedEditTests.IsNewItemNotice));
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, acme.Session.TryUnlock(running.PathOf("acme"), master.Value));
        }

        running.Shell.UnlockedElsewhere(acme.Session);
        var edited = typeof(ShellViewModel).GetMethod("OnTerminalEdited", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (var save = 1; save <= saves; save++)
        {
            edited.Invoke(running.Shell, [null, new EditDone(EditAction.Set, EditOutcome.Updated, $"example {save}")]);
            WindowInput.Drain();
        }

        // A vault that locks alone leaves no message naming its item up for longer than any other.
        running.App.Vaults!.LockAlone(acme);
        await Until(() => !acme.Session.IsUnlocked);
        Assert.True(running.Shell.Toasts.Shown.Count <= 1);
        AssertInView();
        await Task.Delay(ToastStack.DurationOf(Strings.NewItemNotSavedAtLock) + TimeSpan.FromSeconds(1), Token);
        WindowInput.Drain();
        Assert.Empty(running.Shell.Toasts.Shown);

        running.ToFront();
        AssertInView();

        void AssertInView()
        {
            var notice = running.Main.GetVisualDescendants().OfType<ToastBox>()
                .Single(box => box.DataContext is Toast toast && DroppedEditTests.IsNewItemNotice(toast));
            Assert.True(notice.IsEffectivelyVisible);
            Assert.DoesNotContain(notice.GetVisualAncestors(), ancestor => ancestor is ScrollViewer { Name: "Reports" });
            var top = notice.TranslatePoint(default, running.Main)!.Value.Y;
            Assert.InRange(top, 0, running.Main.Bounds.Height - notice.Bounds.Height);
        }
    });

    /// <summary>A window told it is active while the system keeps the keyboard elsewhere is not the one in use.</summary>
    [Fact]
    public Task A_window_without_the_keyboard_leaves_the_unlock_to_the_card() => With(MainWindow.InUse, async running =>
    {
        running.Keyboard.Gives = false;
        Assert.True(running.Main.IsActive);
        await running.AskAsync();
        Assert.NotNull(running.App.UnlockCard);
        running.App.UnlockCard.Close();
    });

    [Fact]
    public Task Closing_the_card_refuses_the_browsers_request() => With(MainWindow.Hidden, async running =>
    {
        var token = await running.AskAsync();
        running.App.UnlockCard!.Close();
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Gone);
        Assert.False(running.HasWaiting);
    });

    /// <summary>
    /// The request was the person's own click in their paired browser, so nothing more is pressed. "Use Password…" in the system's prompt arrives
    /// as its Cancel, so either leaves the card up with the keyboard and its box ready, and closing the card is the no.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Touch_ID_asks_at_once_on_the_card_and_its_cancel_leaves_the_box_ready(bool allowed) => With(MainWindow.Hidden, async running =>
    {
        await running.LockAfterUnlockAsync();
        using var prompt = new HeldPrompt(running.Keys);

        var token = await running.AskAsync();
        await Until(() => prompt.IsUp);
        var card = running.App.UnlockCard!;

        // The system's prompt has the keyboard while it asks.
        running.Keyboard.AsksSystem = true;
        WindowInput.Deactivate(card);
        running.Clock.Advance(TimeSpan.FromSeconds(5));
        WindowInput.Drain();
        Assert.False(card.IsArmed);
        running.Keyboard.AsksSystem = false;
        prompt.Answer(allowed ? KeyOutcome.Released : KeyOutcome.Cancelled);

        if (!allowed)
        {
            await Until(() => card.IsArmed && !FormOf(card).Busy);
            Assert.Equal(UnlockWaitState.Waiting, running.App.WaitingList!.StateOf(token));
            Assert.Equal(0, running.Keyboard.GivenTo);
            WindowInput.Type(card, TempVault.Password);
            Assert.Equal(TempVault.Password.Length, FormOf(card).MaskedLength);
            WindowInput.Enter(card);
        }

        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Unlocked);
        await Until(() => running.App.UnlockCard is null);
        Assert.True(running.App.Vaults!.InView.Session.IsUnlocked);
    }, quickUnlock: true);

    [Fact]
    public Task Cancelling_Touch_ID_in_the_window_leaves_the_request_waiting_too() => With(MainWindow.InUse, async running =>
    {
        await running.LockAfterUnlockAsync();
        using var prompt = new HeldPrompt(running.Keys);
        var token = await running.AskAsync();
        await Until(() => prompt.IsUp);
        prompt.Answer(KeyOutcome.Cancelled);
        await Until(() => !running.Form.Busy);
        WindowInput.Drain();
        Assert.Equal(UnlockWaitState.Waiting, running.App.WaitingList!.StateOf(token));
        await Running.UnlockAsync(running.Form);
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Unlocked);
    }, quickUnlock: true);

    /// <summary>The last open vault locking changes the window's screen, not the card someone is typing on.</summary>
    [Fact]
    public Task A_lock_elsewhere_leaves_the_card_and_what_is_typed_on_it() => With(MainWindow.Behind, async running =>
    {
        var acme = await running.AddLockedAsync();
        running.Show(BrowserShow.NewLogin, "acme");
        var card = await running.ArmedCardAsync();
        WindowInput.Type(card, TempVault.Password[..3]);

        await running.App.Vaults!.LockAloneAsync(running.App.Vaults.InView, VaultLockReason.Manual);
        await Until(() => running.Root is UnlockView);
        WindowInput.Drain();

        Assert.Same(card, running.App.UnlockCard);
        Assert.True(card.IsVisible);
        Assert.Equal(3, FormOf(card).MaskedLength);
        Assert.Equal(0, running.Keyboard.GivenTo);
        WindowInput.Type(card, TempVault.Password[3..]);
        WindowInput.Enter(card);
        await Until(() => running.Root is ShellView && running.Shell.Content is EntriesViewModel { NewItem: not null });
        Assert.True(acme.Session.IsUnlocked);
        Assert.Null(running.App.UnlockCard);
    });

    /// <summary>
    /// Every window of keypaste's shares one focus, which takes the keys of each, so a box the window behind focuses gets none of the card's: in
    /// the card's first second, while it is typed on, or as it takes the last of them. It has the focus once the card is gone.
    /// </summary>
    [Fact]
    public Task A_box_focused_behind_the_card_takes_none_of_its_keys() => With(MainWindow.Behind, async running =>
    {
        await running.AskAsync();
        var card = running.App.UnlockCard!;
        var behind = running.Main.GetVisualDescendants().OfType<MaskedInput>().First(box => box.Name == "Password");

        void TypeWithFocusBehind(string text)
        {
            behind.Focus();
            WindowInput.Type(card, text);
            Assert.Equal(0, running.Form.MaskedLength);
        }

        TypeWithFocusBehind("early");
        Assert.Equal(0, FormOf(card).MaskedLength);
        await running.ArmedCardAsync();
        TypeWithFocusBehind("abc");
        Assert.Equal(3, FormOf(card).MaskedLength);
        card.Finish();
        TypeWithFocusBehind("rest");
        Assert.True(card.IsVisible);

        running.Clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => !card.IsVisible);
        running.Main.Activate();
        WindowInput.Type(running.Main, "z");
        Assert.Equal(1, running.Form.MaskedLength);
    });

    /// <summary>A wrong password leaves the card's box with the keyboard for the next try, with its second's guard and Escape as before, though the window behind shows the same vault.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public Task A_wrong_password_keeps_the_keyboard_on_the_card_with_the_window_behind(bool closes, bool clicksUnlock) => With(MainWindow.Behind, async running =>
    {
        var token = await running.AskAsync();
        var card = await running.ArmedCardAsync();
        WindowInput.Type(card, "wrong");

        // A press takes the focus to the button.
        if (clicksUnlock)
        {
            var unlock = card.FindControl<Button>("CardUnlock")!;
            await Until(() => card.HasBeenInFront);
            WindowInput.Press(card, unlock);
            Assert.True(unlock.IsKeyboardFocusWithin);
            WindowInput.Release(card, unlock);
        }
        else
        {
            WindowInput.Enter(card);
        }

        await Until(() => FormOf(card) is { Busy: false, IsPasswordRefused: true });
        WindowInput.Drain();

        var box = card.FindControl<MaskedInput>("Password")!;
        Assert.True(box.IsKeyboardFocusWithin);
        Assert.True(card.IsArmed);
        WindowInput.Type(card, TempVault.Password);
        Assert.Equal((TempVault.Password.Length, 0), (FormOf(card).MaskedLength, running.Form.MaskedLength));

        if (closes)
        {
            WindowInput.Escape(card);
            await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Gone);
            Assert.Null(running.App.UnlockCard);
            return;
        }

        WindowInput.Enter(card);
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Unlocked);
    });

    /// <summary>A request names a vault by its own path, also where it was opened through a linked folder, and it is the same remembered vault.</summary>
    [Fact]
    public Task A_vault_opened_through_a_linked_folder_is_the_one_remembered() => HeadlessSession.On(() =>
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows needs a privilege to make a link");
        using var fixture = new TempVault();
        var link = Path.Combine(fixture.Home, "linked");
        Directory.CreateSymbolicLink(link, Path.GetDirectoryName(fixture.Path_)!);
        var opened = Path.Combine(link, Path.GetFileName(fixture.Path_));
        RecentVaults.Save(KeypasteHome.RecentPath(fixture.Home), RecentVaults.Remember([], opened, AppClock.Start, Path.Combine(fixture.Home, "gone.key")));

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(), home: fixture.Home);
        using var form = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        Assert.True(form.Offer(fixture.Path_));
        Assert.True(form.IsRemembered);
        Assert.False(form.OpensOnCard);
    });

    /// <summary>The vault opening another way ends the card, which keeps the keyboard until the typing stops, so no end of a password reaches the page.</summary>
    [Fact]
    public Task A_card_ended_while_someone_types_keeps_the_rest_from_the_browser() => With(MainWindow.Behind, async running =>
    {
        var acme = await running.AddLockedAsync();
        running.Show(BrowserShow.Unlock, "acme");
        var card = await running.ArmedCardAsync();
        WindowInput.Type(card, "abc");

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, acme.Session.TryUnlock(running.PathOf("acme"), master.Value));
        }

        await Until(() => card.IsEnding);
        Assert.Equal(0, FormOf(card).MaskedLength);
        running.Clock.Advance(TimeSpan.FromSeconds(0.6));
        WindowInput.Type(card, "d");
        running.Clock.Advance(TimeSpan.FromSeconds(0.6));
        WindowInput.Drain();
        Assert.True(card.IsVisible, "the card gave the keyboard back within a second of a key");
        Assert.Equal((0, (nint)0), (FormOf(card).MaskedLength, running.Keyboard.GivenTo));

        running.Clock.Advance(TimeSpan.FromSeconds(0.4));
        await Until(() => !card.IsVisible);
        Assert.Equal(_browser, running.Keyboard.GivenTo);
        Assert.Null(running.App.UnlockCard);
    });

    [Fact]
    public Task New_login_with_every_vault_locked_goes_on_after_the_unlock() => With(MainWindow.Hidden, async running =>
    {
        running.Show(BrowserShow.NewLogin, "test");
        Assert.Contains("Chrome asked to add a login.", Words(running.App.UnlockCard!));
        await Running.UnlockAsync(FormOf(running.App.UnlockCard!));
        await Until(() => running.Root is ShellView && running.Shell.Content is EntriesViewModel { NewItem: not null });
        Assert.Equal(1, running.Raised);
        Assert.Null(running.App.UnlockCard);
    });

    [Fact]
    public Task New_login_asked_while_another_vaults_card_is_half_typed_gets_the_next_card() => With(MainWindow.Behind, async running =>
    {
        await running.AddLockedAsync();
        running.Add("beta", Needs.Nothing);
        running.Show(BrowserShow.Unlock, "beta");
        var beta = await running.ArmedCardAsync();
        WindowInput.Type(beta, TempVault.Password[..3]);
        running.Show(BrowserShow.NewLogin, "acme");
        Assert.Same(beta, running.App.UnlockCard);

        WindowInput.Type(beta, TempVault.Password[3..]);
        WindowInput.Enter(beta);
        await Until(() => running.App.UnlockCard is { } next && next != beta);
        Assert.Equal(["Chrome asked to add a login."], Words(running.App.UnlockCard!).Where(words => words.StartsWith("Chrome", StringComparison.Ordinal)));
        await Running.UnlockAsync(FormOf(running.App.UnlockCard!));
        await Until(() => running.Shell.Content is EntriesViewModel { NewItem: not null });
        Assert.False(running.HasWaiting);
    });

    [Fact]
    public Task New_login_refused_on_the_card_never_opens_later() => With(MainWindow.Hidden, async running =>
    {
        running.Show(BrowserShow.NewLogin, "test");
        running.App.UnlockCard!.Close();
        WindowInput.Drain();
        Assert.False(running.HasWaiting);

        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        WindowInput.Drain();
        Assert.Null((running.Shell.Content as EntriesViewModel)?.NewItem);
        Assert.Equal(0, running.Raised);
    });

    /// <summary>A no, or an ask left to expire, holds the page's next ask back, Touch ID with it, as it holds back the browser's own requests, and the browser is told why.</summary>
    [Theory]
    [InlineData(BrowserShow.Unlock, false)]
    [InlineData(BrowserShow.NewLogin, false)]
    [InlineData(BrowserShow.Unlock, true)]
    [InlineData(BrowserShow.NewLogin, true)]
    public Task An_unanswered_ask_in_the_pages_list_holds_the_next_one_back(BrowserShow what, bool expires) => With(MainWindow.Hidden, async running =>
    {
        await running.LockAfterUnlockAsync();
        running.Keys.Response = KeyOutcome.Cancelled;
        var before = running.Keys.Asked;
        Assert.Null(running.Show(what, "test"));
        await Until(() => running.Keys.Asked == before + 1 && running.App.UnlockCard?.DataContext is UnlockViewModel { Busy: false });

        if (expires)
        {
            running.Clock.Advance(WaitingToUnlock.Expiry);
            await Until(() => running.App.UnlockCard is { IsExpired: true });
        }

        running.App.UnlockCard!.Close();
        WindowInput.Drain();

        Assert.Equal("an unlock for a browser was cancelled or left unanswered a moment ago; ask again later", running.Show(what, "test"));
        Assert.Null(running.App.UnlockCard);
        Assert.Equal(before + 1, running.Keys.Asked);

        running.Clock.Advance(BrowserUnlocks.FirstHoldBack);
        Assert.Null(running.Show(what, "test"));
        Assert.NotNull(running.App.UnlockCard);
        await Until(() => running.Keys.Asked == before + 2);
    }, quickUnlock: true);

    [Fact]
    public Task The_window_taking_over_closes_the_card_and_refuses_nothing() => With(MainWindow.Behind, async running =>
    {
        var token = await running.AskAsync();
        var card = await running.ArmedCardAsync();
        WindowInput.Type(card, "abc");
        running.Main.Activate();
        await Until(() => running.App.UnlockCard is null);

        // A window drawn without a screen isn't told the other one took the keyboard.
        WindowInput.Deactivate(card);
        await Until(() => !card.IsVisible);
        Assert.Equal(UnlockWaitState.Waiting, running.App.WaitingList!.StateOf(token));
        Assert.False(running.Form.IsAsleep);
        await Running.UnlockAsync(running.Form);
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Unlocked);
        await Until(() => running.Hidden == 1);
    });

    /// <summary>The window beside it shows another vault, so there is nothing there to take the unlock over.</summary>
    [Fact]
    public Task The_window_showing_another_vault_leaves_the_card() => With(MainWindow.Behind, async running =>
    {
        await running.AddLockedAsync();
        running.Show(BrowserShow.Unlock, "acme");
        var card = running.App.UnlockCard!;
        running.Main.Activate();
        WindowInput.Drain();
        Assert.Same(card, running.App.UnlockCard);
        Assert.True(running.HasWaiting);
        card.Close();
    });

    [Fact]
    public Task What_was_typed_goes_with_the_request_that_expired() => With(MainWindow.Hidden, async running =>
    {
        await running.AskAsync();
        var card = await running.ArmedCardAsync();
        WindowInput.Type(card, "abc");
        running.Clock.Advance(WaitingToUnlock.Expiry);
        await Until(() => card.IsExpired);
        Assert.Equal(0, FormOf(card).MaskedLength);

        running.Clock.Advance(BrowserUnlocks.FirstHoldBack);
        await running.AskAsync(pair: false);
        await Until(() => !card.IsExpired);
        Assert.Same(card, running.App.UnlockCard);
        Assert.False(card.IsArmed, "the next request found the card armed for the last one");
        running.Clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => card.IsArmed);
        WindowInput.Type(card, "x");
        Assert.Equal(1, FormOf(card).MaskedLength);
    });

    [Fact]
    public Task The_same_ask_pressed_again_is_one_request_and_one_sentence() => With(MainWindow.Hidden, running =>
    {
        running.Show(BrowserShow.Unlock, "test");
        running.Show(BrowserShow.Unlock, "test");
        Assert.Single(Words(running.App.UnlockCard!), "Chrome asked to unlock test.");
        Assert.Single(FormOf(running.App.UnlockCard!).Waiting);
        return Task.CompletedTask;
    });

    /// <summary>Unlock… in the page's list names no request, so the card says which browser asked and for what, and goes with the unlock.</summary>
    [Theory]
    [InlineData(MainWindow.InUse)]
    [InlineData(MainWindow.Behind)]
    [InlineData(MainWindow.Hidden)]
    public Task Unlock_in_the_pages_list_follows_the_same_rule(MainWindow window) => With(window, async running =>
    {
        var acme = await running.AddLockedAsync();
        _ = running.App.Vaults!.Pairings.ShowAsync(BrowserShow.Unlock, "acme", NewLoginPage.None, "Chrome", CancellationToken.None);
        WindowInput.Drain();

        if (window == MainWindow.InUse)
        {
            Assert.Null(running.App.UnlockCard);
            Assert.IsType<LockedVaultViewModel>(running.Shell.Content);
            return;
        }

        var card = running.App.UnlockCard!;
        Assert.Contains("Chrome asked to unlock acme.", Words(card));
        await Running.UnlockAsync(Assert.IsType<UnlockViewModel>(card.DataContext));
        await Until(() => running.App.UnlockCard is null);
        Assert.True(acme.Session.IsUnlocked);
        Assert.False(running.Main.IsActive);
        Assert.False(running.HasWaiting);
    });

    /// <summary>New login over the browser says to click first, in the kind's own line, until the window has had the keyboard once.</summary>
    [Theory]
    [InlineData(MainWindow.Behind)]
    [InlineData(MainWindow.Hidden)]
    public Task New_login_comes_up_over_the_browser_and_asks_for_a_click(MainWindow window) => With(window, async running =>
    {
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        _ = running.App.Vaults!.Pairings.ShowAsync(BrowserShow.NewLogin, "test", NewLoginPage.Of("https://github.com/login"), "Chrome", CancellationToken.None);
        await Until(() => running.Main.GetVisualDescendants().OfType<NewItemSheet>().Any(sheet => sheet.IsEffectivelyVisible));

        Assert.True(running.Main.IsVisible);
        Assert.False(running.Main.IsActive, "New login took the keyboard from the browser");
        Assert.Equal(1, running.Raised);
        var line = running.Main.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "NewItemClickFirst");
        DrawnFrame.AssertDrawn(running.Main);
        Assert.True(line.IsEffectivelyVisible);
        Assert.Equal(Strings.ClickHereThenType, line.Text);
        var rows = running.Main.GetVisualDescendants().OfType<ScrollViewer>().Single(part => part.Name == "NewItemRows");
        var top = rows.Bounds;
        Assert.Equal(Strings.ClickHereThenType, Said(running.Main));

        // The notice of the vault agents now use, up since the unlock, stays clear of the form.
        var notice = At(running.Main.GetVisualDescendants().OfType<ToastBox>().Single(toast => toast.IsEffectivelyVisible));
        Assert.False(notice.Intersects(At(line)));
        Assert.All(rows.GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible), row => Assert.False(notice.Intersects(At(row)), $"the notice covers {row.Label}"));

        // A press on the words themselves, as they ask, leaves the name taking what is typed.
        WindowInput.Press(running.Main, line);
        running.Main.Activate();
        WindowInput.Release(running.Main, line);
        DrawnFrame.AssertDrawn(running.Main);
        Assert.False(line.IsVisible);
        Assert.Empty(Said(running.Main));
        Assert.Equal(top, rows.Bounds);
        WindowInput.Type(running.Main, "typed");
        Assert.Equal("typed", Assert.IsType<EntriesViewModel>(running.Shell.Content).NewItem!.Title);

        WindowInput.Deactivate(running.Main);
        Assert.False(line.IsVisible, "the line came back as the person looked something up in another app");

        Rect At(Control part) => new(part.TranslatePoint(default, running.Main)!.Value, part.Bounds.Size);
    });

    [Fact]
    public Task New_login_in_a_locked_vault_goes_on_once_the_card_opens_it() => With(MainWindow.Behind, async running =>
    {
        await running.AddLockedAsync();
        _ = running.App.Vaults!.Pairings.ShowAsync(BrowserShow.NewLogin, "acme", NewLoginPage.Of("https://github.com/login"), "Chrome", CancellationToken.None);
        WindowInput.Drain();
        var card = running.App.UnlockCard!;
        Assert.Contains("Chrome asked to add a login.", Words(card));
        Assert.Equal(0, running.Raised);

        await Running.UnlockAsync(Assert.IsType<UnlockViewModel>(card.DataContext));
        await Until(() => running.Shell.Content is EntriesViewModel { NewItem.AwaitsClick: true });
        Assert.Equal("https://github.com", Assert.IsType<EntriesViewModel>(running.Shell.Content).NewItem!.Url);
        Assert.Equal(1, running.Raised);
    });

    [Fact]
    public Task A_login_a_browser_asks_to_see_comes_over_it_without_the_keyboard() => With(MainWindow.Behind, async running =>
    {
        var login = await OpenedLoginAsync(running);

        Assert.Null(Show(running, login));

        Assert.Equal(1, running.Raised);
        Assert.False(running.Main.IsActive, "the window took the keyboard from the browser");
        Assert.Equal(login.Title, Assert.IsType<EntriesViewModel>(running.Shell.Content).Detail!.Title);
    });

    /// <summary>Edit in the browser's "Login saved" opens the login just saved over the browser, wherever keypaste's window is.</summary>
    [Theory]
    [InlineData(MainWindow.Behind, false)]
    [InlineData(MainWindow.Behind, true)]
    [InlineData(MainWindow.Hidden, false)]
    [InlineData(MainWindow.NotStarted, false)]
    public Task A_login_a_browser_just_saved_opens_from_its_Edit(MainWindow window, bool isMinimized) => With(window, async running =>
    {
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);

        if (isMinimized)
        {
            running.Main.WindowState = WindowState.Minimized;
        }

        await using var link = await running.LinkAsync();
        var saved = await link.SaveLoginAsync(running.Save("https://shop.example/login"), Token);
        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Saved), (saved?.Outcome, saved?.Written));
        var raised = running.Raised;

        var shown = await link.ShowAsync(running.ShowSaved("https://shop.example/login", saved!.Uuid!), Token);

        Assert.Equal((BrowserOutcome.Done, string.Empty), (shown?.Outcome, shown?.Reason));
        Assert.Equal(raised + 1, running.Raised);
        Assert.True(running.Main.IsVisible);
        Assert.False(running.Main.IsActive, "the window took the keyboard from the browser");
        Assert.Equal("dana", Assert.IsType<EntriesViewModel>(running.Shell.Content).Detail!.Username);
    });

    /// <summary>The browser hears it is not shown while the person's own unsaved work asks first, and once the vault no longer holds it.</summary>
    [Fact]
    public Task A_login_a_browser_asks_to_see_is_not_called_shown_when_it_is_not() => With(MainWindow.Behind, async running =>
    {
        var login = await OpenedLoginAsync(running);

        Assert.Equal("the vault no longer holds that login", Show(running, login with { Uuid = new string('0', 32) }));
        Assert.Equal(0, running.Raised);

        running.Shell.StartLogin(string.Empty, NewLoginPage.Of("https://github.com/login"), awaitsClick: false);
        Assert.IsType<EntriesViewModel>(running.Shell.Content).NewItem!.Username = "typed";

        Assert.Equal("keypaste has something else open, which comes first", Show(running, login));
        Assert.True(running.Shell.HasDiscardPrompt);
        Assert.Equal(1, running.Raised);
    });

    private static async Task<EntryName> OpenedLoginAsync(Running running)
    {
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        Assert.Equal(SavedRead.Current, running.Shell.Anchor.Unlocked!.ReadSavedBrowserItems(out var items));
        return items![0].Name;
    }

    private static string? Show(Running running, EntryName login)
    {
        var answer = running.App.Vaults!.Pairings.ShowLoginAsync(running.Vault, login, CancellationToken.None);
        WindowInput.Drain();
        Assert.True(answer.IsCompletedSuccessfully);
        return answer.GetAwaiter().GetResult();
    }

    /// <summary>
    /// A vault the card can't open is unlocked in the window, which comes over the browser without the keyboard, asks for a click first, lists
    /// the request, and is handed back once the vault opens.
    /// </summary>
    [Theory]
    [InlineData(MainWindow.Behind, Needs.YubiKey)]
    [InlineData(MainWindow.Hidden, Needs.YubiKey)]
    [InlineData(MainWindow.NotStarted, Needs.YubiKey)]
    [InlineData(MainWindow.Behind, Needs.LostKeyFile)]
    [InlineData(MainWindow.Hidden, Needs.LostKeyFile)]
    [InlineData(MainWindow.Hidden, Needs.NeverOpenedHere)]
    public Task A_vault_the_card_cannot_open_is_unlocked_in_the_window(MainWindow window, Needs needs) => With(window, async running =>
    {
        var token = await running.AskAsync();
        Assert.Null(running.App.UnlockCard);
        // Once as the request started keypaste, and again as it arrives.
        Assert.Equal(window == MainWindow.NotStarted ? 2 : 1, running.Raised);
        Assert.True(running.Main.IsVisible);
        Assert.False(running.Main.IsActive, "the window took the keyboard from the browser");
        Assert.Equal("fill github.com", Assert.Single(running.Form.Waiting).Asked);
        AssertAwaitsClick(running.Main);

        // A press on the words themselves, as they ask, leaves the box taking what is typed.
        var line = PasswordLine(running.Main);
        WindowInput.Press(running.Main, line);
        running.Main.Activate();
        WindowInput.Release(running.Main, line);
        DrawnFrame.AssertDrawn(running.Main);
        Assert.Equal(Strings.MasterPassword, line.Text);
        Assert.Empty(Said(running.Main));
        running.Form.ClearHardwareKeyCommand.Execute(null);
        running.Form.ClearKeyfileCommand.Execute(null);
        WindowInput.Drain();
        WindowInput.Type(running.Main, TempVault.Password);
        Assert.Equal(TempVault.Password.Length, running.Form.MaskedLength);
        WindowInput.Enter(running.Main);
        await Until(() => running.Root is ShellView);

        Assert.Equal(UnlockWaitState.Unlocked, running.App.WaitingList!.StateOf(token));
        await Until(() => running.Hidden == 1);
    }, needs: needs);

    [Fact]
    public Task Closing_the_window_refuses_the_request_it_came_for() => With(MainWindow.Hidden, async running =>
    {
        var token = await running.AskAsync();
        running.Main.Close();
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Gone);
        Assert.False(running.Main.IsVisible);
    }, needs: Needs.YubiKey);

    /// <summary>An agent's request needs the same unlock, so it comes where that can be done too, and keypaste stays for what it asks next.</summary>
    [Fact]
    public Task An_agents_request_for_such_a_vault_comes_in_the_window_too() => With(MainWindow.Hidden, async running =>
    {
        var name = LockedAppEndpoint.NameFor(VaultIdentity.Of(running.App.Vaults!.Home, running.Vault));
        string? token = null;
        await Eventually.HoldsAsync(
            async () =>
            {
                WindowInput.Drain();
                (token, _) = await LockedAppEndpoint.WaitAsync(name, UnlockWaitKind.Agent, TempVault.Agent, "a value", Token);
                return token is not null;
            },
            TimeSpan.FromSeconds(10),
            "the locked app never answered the agent");
        await Until(() => running.Raised == 1);
        Assert.Null(running.App.UnlockCard);
        AssertAwaitsClick(running.Main);
    }, needs: Needs.YubiKey);

    /// <summary>With a vault open, what the locked one named needs decides, whatever another locked one needs.</summary>
    [Fact]
    public Task The_vault_asked_for_decides_between_the_card_and_the_window() => With(MainWindow.Behind, async running =>
    {
        var acme = await running.AddLockedAsync(Needs.YubiKey);
        running.Add("beta", Needs.Nothing);

        _ = running.App.Vaults!.Pairings.ShowAsync(BrowserShow.Unlock, "beta", NewLoginPage.None, "Chrome", CancellationToken.None);
        WindowInput.Drain();
        Assert.Contains("Chrome asked to unlock beta.", Words(running.App.UnlockCard!));
        Assert.Equal(0, running.Raised);
        running.App.UnlockCard!.Close();
        running.Clock.Advance(BrowserUnlocks.FirstHoldBack);

        _ = running.App.Vaults.Pairings.ShowAsync(BrowserShow.Unlock, "acme", NewLoginPage.None, "Chrome", CancellationToken.None);
        WindowInput.Drain();
        Assert.Null(running.App.UnlockCard);
        Assert.Equal(1, running.Raised);
        Assert.False(running.Main.IsActive);
        AssertAwaitsClick(running.Main);
        var form = Assert.IsType<LockedVaultViewModel>(running.Shell.Content).Unlock;
        Assert.Equal("unlock acme", Assert.Single(form.Waiting).Asked);

        running.Main.Activate();
        form.ClearHardwareKeyCommand.Execute(null);
        await Running.UnlockAsync(form);
        await Until(() => running.Hidden == 1);
        Assert.True(acme.Session.IsUnlocked);
    });

    [Fact]
    public Task New_login_in_such_a_vault_goes_on_once_the_window_opens_it() => With(MainWindow.Behind, async running =>
    {
        await running.AddLockedAsync(Needs.YubiKey);
        _ = running.App.Vaults!.Pairings.ShowAsync(BrowserShow.NewLogin, "acme", NewLoginPage.Of("https://github.com/login"), "Chrome", CancellationToken.None);
        WindowInput.Drain();
        Assert.Null(running.App.UnlockCard);
        AssertAwaitsClick(running.Main);

        running.Main.Activate();
        var form = Assert.IsType<LockedVaultViewModel>(running.Shell.Content).Unlock;
        form.ClearHardwareKeyCommand.Execute(null);
        await Running.UnlockAsync(form);
        await Until(() => running.Shell.Content is EntriesViewModel { NewItem: not null });
        var login = Assert.IsType<EntriesViewModel>(running.Shell.Content).NewItem!;
        Assert.Equal("https://github.com", login.Url);
        Assert.False(login.AwaitsClick, "the person is in the window already");
        Assert.Equal(0, running.Hidden);
    });

    /// <summary>A request left to expire ends what it asked for: an unlock made later, for something else, neither starts a login nor leaves the window.</summary>
    [Theory]
    [InlineData(BrowserShow.NewLogin)]
    [InlineData(BrowserShow.Unlock)]
    public Task An_expired_request_does_nothing_at_a_later_unlock(BrowserShow what) => With(MainWindow.Behind, async running =>
    {
        await running.AddLockedAsync(Needs.YubiKey);
        _ = running.App.Vaults!.Pairings.ShowAsync(what, "acme", NewLoginPage.Of("https://github.com/login"), "Chrome", CancellationToken.None);
        WindowInput.Drain();
        running.Clock.Advance(WaitingToUnlock.Expiry);
        await Until(() => !running.HasWaiting);
        WindowInput.Drain();

        running.Main.Activate();
        var form = Assert.IsType<LockedVaultViewModel>(running.Shell.Content).Unlock;
        form.ClearHardwareKeyCommand.Execute(null);
        await Running.UnlockAsync(form);
        await Until(() => running.Shell.Content is EntriesViewModel);
        WindowInput.Drain();
        Assert.Null(Assert.IsType<EntriesViewModel>(running.Shell.Content).NewItem);
        Assert.Equal(0, running.Hidden);
    });

    private static TextBlock PasswordLine(Window main) =>
        main.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PasswordLabel" && text.IsEffectivelyVisible);

    /// <summary>The window says to click first, and its box has neither the focused edge nor the caret of one that takes keys.</summary>
    private static void AssertAwaitsClick(Window main)
    {
        DrawnFrame.AssertDrawn(main);
        Assert.Equal(Strings.ClickHereThenTypeTheVaultPassword, PasswordLine(main).Text);
        var box = main.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "Password" && input.IsEffectivelyVisible);
        Assert.True(KeyboardHold.GetIsElsewhere(box));
        Assert.Contains("awaits-keyboard", box.Classes);
    }

    /// <summary>What the window last told a screen reader, which can still read it there.</summary>
    private static string Said(Window main) => main.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live")).Text ?? string.Empty;

    private static UnlockViewModel FormOf(Window card) => Assert.IsType<UnlockViewModel>(card.DataContext);

    private static List<string> Words(Window card) =>
        [.. card.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Inlines is { Count: > 0 } runs ? runs.Text! : text.Text ?? string.Empty)];

    private static Task Until(Func<bool> condition) => ClosingTheMainWindowTests.Until(condition);

    private static Task With(MainWindow window, Func<Running, Task> test, bool quickUnlock = false, Needs needs = Needs.Nothing) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        Assert.True(AppClaim.TryAcquire(fixture.Home, out var claim));
        using var held = claim;
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var running = new Running(fixture);
        running.Remember(fixture.Path_, needs);
        using var app = new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = ClosingTheMainWindowTests.Tray(fixture, stays: true),
            Claim = claim,
            Notifications = new NoSystemNotifications(),
            QuickUnlockKeys = () => quickUnlock ? running.Keys : null,
            HideApp = () => running.Hidden++,
            RaiseWithoutFocus = _ => running.Raised++,
            WindowKeyboard = running.Keyboard,
            Clock = running.Clock,
            HardwareKeys = () => new SoftwareYubiKey(SoftwareYubiKey.KeePassXcTestSecret),
            HandedPath = window == MainWindow.NotStarted ? fixture.Path_ : null,
        };
        running.App = app;
        app.Launch(lifetime, background: window == MainWindow.Hidden, forRequest: window == MainWindow.NotStarted);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        if (window is MainWindow.InUse or MainWindow.Behind)
        {
            running.Main.Show();
            running.Main.Activate();
        }

        WindowInput.Drain();

        if (window == MainWindow.Behind)
        {
            WindowInput.Deactivate(running.Main);
        }

        WindowInput.Drain();

        if (quickUnlock)
        {
            app.Authority!.Session.TurnedOnEarlier(fixture.Path_);
        }

        Assert.True(running.Form.Offer(fixture.Path_));
        await test(running);
        running.Main.Close();
    });

    private sealed class Running(TempVault fixture)
    {
        internal App App { get; set; } = null!;

        internal FakeWindowKeyboard Keyboard { get; } = new() { App = _browser };

        internal FakeQuickUnlockKeys Keys { get; } = new(MachineQuickUnlock.TouchIdName);

        internal ManualClock Clock { get; } = new();

        internal int Hidden { get; set; }

        internal int Raised { get; set; }

        private readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        internal string Vault => fixture.Path_;

        internal bool HasWaiting => App.WaitingList!.Next(_ => true) is not null;

        internal string PathOf(string name) => Path.Combine(fixture.Home, $"{name}.kdbx");

        internal Window Main => App.Main!;

        internal object? Root => Main.FindControl<ContentControl>("Root")!.Content;

        internal UnlockViewModel Form => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root).DataContext);

        internal ShellViewModel Shell => Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(Root).DataContext);

        /// <summary>Asks as the browser's relay does, under a pairing this home lists, and returns the token it is held under.</summary>
        /// <param name="pair">Whether to pair the browser first, as it is once.</param>
        internal async Task<string> AskAsync(bool pair = true)
        {
            var home = App.Vaults!.Home;
            var key = _key;

            if (pair)
            {
                using var vault = ClaimedVault.Create(Path.Combine(fixture.Home, "pairs.kdbx"), TempVault.Password);
                vault.Save();
                var pairings = App.Vaults.Pairings.File;
                Assert.True(pairings.TryAdd([new PairingVault(vault, edit => { edit(vault); vault.Save(); return AgentSave.Saved; })], "laptop", BrowserIdentity.ChromeWebStore, key, Clock.GetUtcNow(), out var problem), problem);
            }

            var name = BrowserUnlockEndpoint.NameFor(VaultIdentity.Of(home, Vault));
            var ask = new BrowserUnlockAsk(BrowserIdentity.ChromeWebStore.Caller, "laptop", key, "https://github.com/login", "get-logins");
            (string? Token, string Refusal) reply = default;
            await Eventually.HoldsAsync(
                async () =>
                {
                    WindowInput.Drain();
                    reply = await BrowserUnlockEndpoint.AskAsync(name, ask, Token);
                    return reply.Token is not null || reply.Refusal.Length > 0;
                },
                TimeSpan.FromSeconds(10),
                "the locked app never answered the browser");
            Assert.True(reply.Token is not null, reply.Refusal);
            WindowInput.Drain();
            return reply.Token;
        }

        /// <summary>What a press in the page's list asks for, answered before the unlock: null once shown, or why not.</summary>
        internal string? Show(BrowserShow what, string vault)
        {
            var answer = App.Vaults!.Pairings.ShowAsync(what, vault, NewLoginPage.Of("https://github.com/login"), "Chrome", CancellationToken.None);
            WindowInput.Drain();
            Assert.True(answer.IsCompletedSuccessfully);
            return answer.GetAwaiter().GetResult();
        }

        private string _session = string.Empty;

        /// <summary>A paired browser's connection to the open vault.</summary>
        internal async Task<BrowserLink> LinkAsync()
        {
            var session = App.Authority!.Session;
            var vault = new PairingVault(session.Unlocked!, edit => SessionHost.Saved(session.WriteFor(session.Lifetime!, edit, changed => changed)));
            Assert.True(App.Vaults!.Pairings.File.TryAdd([vault], "laptop", BrowserIdentity.ChromeWebStore, _key, Clock.GetUtcNow(), out var problem), problem);

            var link = await BrowserLink.TryConnectAsync(Assert.IsType<AuthorityStatus.Serving>(App.Authority.Status).Endpoint, TimeSpan.FromSeconds(10), Token);
            Assert.NotNull(link);
            _session = (await link.AttachAsync(new AttachRequest(Vault) { Browser = BrowserIdentity.ChromeWebStore.Caller }, Token))!.Session!;
            Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(new BrowserCheckRequest("laptop", _key) { Vault = Vault, Session = _session }, Token))?.Outcome);
            return link;
        }

        internal BrowserSaveRequest Save(string url) => new("laptop", _key, url, BrowserWrite.Automatic) { Username = "dana", Password = "pw-one", Vault = Vault, Session = _session };

        internal BrowserShowRequest ShowSaved(string url, string uuid) => new(BrowserShow.Login) { Url = url, Uuid = uuid, Vault = Vault, Session = _session };

        internal async Task<UnlockCardWindow> ArmedCardAsync()
        {
            var card = App.UnlockCard!;
            Clock.Advance(TimeSpan.FromSeconds(1));
            await Until(() => card.IsArmed);
            return card;
        }

        internal async Task LockAsync()
        {
            await App.Vaults!.LockAllAsync(VaultLockReason.Manual);
            await Until(() => Root is UnlockView);
        }

        /// <summary>Opens the vault on the card over the browser, for what the browser asks.</summary>
        internal async Task UnlockOnCardAsync(bool pair = true)
        {
            await AskAsync(pair);
            var card = await ArmedCardAsync();
            WindowInput.Type(card, TempVault.Password);
            WindowInput.Enter(card);
            await Until(() => Root is ShellView);
            Assert.False(Main.IsActive);
        }

        internal void ToFront()
        {
            Main.Show();
            Main.Activate();
            WindowInput.Drain();
        }

        /// <summary>Locks every vault with Touch ID able to open the one in the window.</summary>
        internal async Task LockAfterUnlockAsync()
        {
            await UnlockAsync(Form);
            await Until(() => Root is ShellView);
            await LockAsync();
        }

        /// <summary>Opens the vault in the window and lists a second one beside it, locked.</summary>
        internal async Task<OpenVault> AddLockedAsync(Needs needs = Needs.Nothing)
        {
            await UnlockAsync(Form);
            await Until(() => Root is ShellView);
            return Add("acme", needs);
        }

        internal OpenVault Add(string name, Needs needs)
        {
            var path = PathOf(name);
            File.Copy(fixture.Path_, path);
            Remember(path, needs);
            return App.Vaults!.Add(path);
        }

        /// <summary>What an earlier unlock here left remembered of the vault, for one that needs what the card can't take.</summary>
        internal void Remember(string vault, Needs needs)
        {
            if (needs == Needs.NeverOpenedHere)
            {
                return;
            }

            var recent = KeypasteHome.RecentPath(KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)));
            var keyfile = needs == Needs.LostKeyFile ? Path.Combine(fixture.Home, "gone.key") : null;
            Assert.True(RecentVaults.Save(recent, RecentVaults.Remember(RecentVaults.Load(recent), vault, AppClock.Start, keyfile, needs == Needs.YubiKey ? 2 : null)));
        }

        internal static async Task UnlockAsync(UnlockViewModel form)
        {
            foreach (var c in TempVault.Password)
            {
                form.Type(c);
            }

            await form.UnlockAsync();
            WindowInput.Drain();
        }
    }
}
