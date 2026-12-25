using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop;

/// <summary>
/// The one owner of a locked vault's unlock while a request waits for it: where it is asked for, on the unlock card or in keypaste's window,
/// and how that ends.
/// </summary>
/// <remarks>
/// <para>
/// A request itself lives in <see cref="WaitingToUnlock"/>, from asked to unlocked, refused, withdrawn or expired. What a browser asked for
/// after the unlock is kept by its request's token and done only once that list says the vault was unlocked for it, so nothing is left pending
/// after its request has ended.
/// </para>
/// <para>
/// The card has a form of its own, so neither a lock elsewhere nor the window changing its screen takes it away. It ends as its vault opens, as
/// the person closes it, which refuses a browser's requests, or as the window takes the unlock over, which refuses none (THREATS.md T-7, T-69).
/// </para>
/// </remarks>
internal sealed class RequestedUnlock
{
    private readonly Dictionary<string, AfterUnlock> _afterUnlocks = new(StringComparer.Ordinal);
    private UnlockCardWindow? _card;
    private AppVaultSession? _cardSession;

    /// <summary>What follows the unlock of a browser's request: New login, or keypaste going back behind the browser where its window did the unlock.</summary>
    private sealed record AfterUnlock(string Vault, Action? StartLogin)
    {
        /// <summary>Whether keypaste goes back: null until the window asks, and once it is no, it stays so.</summary>
        internal bool? HandsBack { get; set; }
    }

    /// <summary>The list every request waits in, or null while the app holds none.</summary>
    internal required Func<WaitingList?> Waiting { get; init; }

    /// <summary>Whether keypaste's window is in front with the keyboard.</summary>
    internal required Func<bool> IsWindowInUse { get; init; }

    /// <summary>Whether keypaste's window shows a vault's unlock form now.</summary>
    internal required Func<string, bool> IsAskedInWindow { get; init; }

    /// <summary>The vault the unlock screen shows, or null.</summary>
    internal required Func<string?> VaultOnScreen { get; init; }

    /// <summary>The session that opens a vault the window lists and has locked, or null for one it doesn't list.</summary>
    internal required Func<string, AppVaultSession?> Locked { get; init; }

    /// <summary>The vault a session has open, or null.</summary>
    internal required Func<AppVaultSession, string?> PathOf { get; init; }

    /// <summary>Makes a form of the card's own for a locked vault.</summary>
    internal required Func<AppVaultSession, string, UnlockViewModel> NewForm { get; init; }

    /// <summary>Makes the card for its form.</summary>
    internal required Func<UnlockViewModel, UnlockCardWindow> NewCard { get; init; }

    /// <summary>Puts the window at a vault's unlock form: for a browser's request while the window is in use, it takes the place of a vault being created there.</summary>
    internal required Func<string, bool, UnlockViewModel?> ShowInWindow { get; init; }

    /// <summary>Puts the window's own forms for a vault to sleep, until the person presses Unlock there.</summary>
    internal required Action<string> SleepInWindow { get; init; }

    /// <summary>Puts the window over the app in use, which keeps the keyboard.</summary>
    internal required Action RaiseWindow { get; init; }

    /// <summary>Puts the browser back in front of keypaste's window.</summary>
    internal required Action HandBack { get; init; }

    /// <summary>The unlock card, or null while none is up.</summary>
    internal UnlockCardWindow? Card => _card;

    /// <summary>A browser's request, held in the list, whose click asked for the unlock.</summary>
    /// <param name="vault">The locked vault's path.</param>
    /// <param name="token">The request's token.</param>
    /// <param name="startLogin">Goes on with New login once the vault is open, or null for a request that ends with the unlock.</param>
    internal void AskForBrowser(string vault, string token, Action? startLogin = null)
    {
        foreach (var ended in _afterUnlocks.Keys.Where(held => Waiting()?.StateOf(held) != UnlockWaitState.Waiting).ToList())
        {
            _afterUnlocks.Remove(ended);
        }

        _afterUnlocks[token] = new AfterUnlock(vault, startLogin);
        Ask(vault, forBrowser: true);
    }

    /// <summary>Puts a vault's unlock in front of the person for a request: on the card over the app in use, or in the window where that is the one in use or the card can't open the vault.</summary>
    /// <param name="vault">The vault, or null for the one the unlock screen shows.</param>
    /// <param name="forBrowser">Whether the person's click in their paired browser asked, so Touch ID or Windows Hello asks at once.</param>
    internal void Ask(string? vault, bool forBrowser)
    {
        if (IsWindowInUse())
        {
            if (forBrowser && vault is not null)
            {
                AskInWindow(vault, forBrowser);
            }

            return;
        }

        if (_card is { DataContext: UnlockViewModel shown } card)
        {
            var same = vault is null || (shown.SelectedPath is { } on && ChosenVault.Same(on, vault));

            // Something typed or asked on the card stays with it, and the request waits there as a row.
            if (same || card.IsEnding || shown.Busy || shown.MaskedLength > 0)
            {
                if (same && forBrowser)
                {
                    card.AskSystemAtOnce();
                }

                return;
            }
        }

        if ((vault ?? VaultOnScreen()) is not { } path || Locked(path) is not { } session)
        {
            if (vault is not null)
            {
                SleepInWindow(vault);
            }

            RaiseWindow();
            return;
        }

        // Its unlock already waits for Touch ID or Windows Hello, whose answer opens it for this request too; a second form would ask again.
        if (session.CanLock)
        {
            return;
        }

        var form = NewForm(session, path);

        // A browser's request ends with the card, so a vault keypaste doesn't remember, which may need a key file, goes to the window for it.
        if (!form.OpensOnCard || (forBrowser && !form.IsRemembered))
        {
            form.Dispose();
            AskInWindow(path, forBrowser);
            return;
        }

        if (!forBrowser)
        {
            SleepInWindow(path);
            form.Wake();
        }

        Show(form, session);

        if (forBrowser)
        {
            _card?.AskSystemAtOnce();
        }
    }

    /// <summary>A vault opened and the window lists it open: its card ends, what its browser's requests asked to follow is done, and a request still waiting for another vault is asked next.</summary>
    /// <param name="opened">The vault's session.</param>
    internal void Opened(AppVaultSession opened)
    {
        var path = PathOf(opened);
        bool IsOpened(string? vault) => vault is not null && path is not null && ChosenVault.Same(vault, path);

        List<AfterUnlock> done = [];

        foreach (var (token, after) in _afterUnlocks.ToList())
        {
            var state = Waiting()?.StateOf(token);

            if (state == UnlockWaitState.Waiting)
            {
                continue;
            }

            _afterUnlocks.Remove(token);

            if (state == UnlockWaitState.Unlocked && IsOpened(after.Vault))
            {
                done.Add(after);
            }
        }

        var card = _card;
        var isCards = ReferenceEquals(_cardSession, opened) || IsOpened((card?.DataContext as UnlockViewModel)?.SelectedPath);

        if (isCards)
        {
            card?.Finish();
        }

        if (done.LastOrDefault(after => after.StartLogin is not null) is { StartLogin: { } startLogin })
        {
            startLogin();
        }
        else if (done.Any(after => after.HandsBack == true))
        {
            HandBack();
        }

        // Otherwise asked once the card has gone, which may still take what is being typed.
        if (!isCards)
        {
            AskNext();
        }
    }

    /// <summary>The window was given the keyboard: where it shows the card's vault to unlock, it takes the unlock over, and the request goes on waiting there.</summary>
    internal void WindowTaken()
    {
        if (_card is not { IsEnding: false, IsExpired: false, DataContext: UnlockViewModel { Busy: false, SelectedPath: { } vault } } || !IsAskedInWindow(vault))
        {
            return;
        }

        // Something typed there for another vault keeps the window.
        if (ShowInWindow(vault, false) is not { } form)
        {
            return;
        }

        var forBrowser = Waiting()?.WakesTheUnlock(vault) == true;
        CloseForWindow();
        Settle(vault, forBrowser);

        if (forBrowser)
        {
            form.Wake();
        }
    }

    /// <summary>The window comes forward for something else, so an unlock a browser asked for there keeps it in front.</summary>
    internal void KeepWindowInFront()
    {
        foreach (var after in _afterUnlocks.Values)
        {
            after.HandsBack = false;
        }
    }

    /// <summary>An agent's or a terminal's request joined the ones for <paramref name="vault"/>, so an unlock a browser asked for in the window keeps it in front.</summary>
    internal void OtherJoined(string vault) => Settle(vault, forBrowser: false);

    /// <summary>The person closed the window: their no to a browser's request it was asking for, unless the card asks instead.</summary>
    internal void WindowClosed()
    {
        if (_card is null)
        {
            Waiting()?.RefuseBrowserUnlock();
        }
    }

    /// <summary>keypaste is quitting.</summary>
    internal void Close()
    {
        var card = _card;
        _card = null;
        card?.Close();
    }

    private void AskInWindow(string vault, bool forBrowser)
    {
        var inUse = IsWindowInUse();
        CloseForWindow();
        var form = ShowInWindow(vault, forBrowser && inUse);

        if (form is not null)
        {
            form.WindowAwaitsClick = !inUse;

            if (forBrowser || !inUse)
            {
                form.Wake();
            }
        }

        if (!inUse)
        {
            RaiseWindow();
        }

        if (forBrowser)
        {
            Settle(vault, forBrowser);
            form?.AskQuickUnlockAtOnce();
        }
    }

    // Keypaste goes back behind the browser after an unlock in its window that was for the browser alone.
    private void Settle(string vault, bool forBrowser)
    {
        var alone = forBrowser && Waiting()?.WaitsBesidesTheUnlock(vault) != true;

        foreach (var after in _afterUnlocks.Values.Where(after => ChosenVault.Same(after.Vault, vault)))
        {
            after.HandsBack = after.HandsBack != false && alone;
        }
    }

    private void Show(UnlockViewModel form, AppVaultSession session)
    {
        var replaced = _card;
        var card = NewCard(form);
        form.PropertyChanged += (_, e) =>
        {
            // The card has no place for the question before a vault's one-time upgrade, so the window asks it.
            if (e.PropertyName == nameof(UnlockViewModel.IsAskingUpgrade) && form is { IsAskingUpgrade: true, SelectedPath: { } vault })
            {
                UiThread.Post(() =>
                {
                    if (ReferenceEquals(_card, card))
                    {
                        AskInWindow(vault, Waiting()?.WakesTheUnlock(vault) == true);
                    }
                });
            }
        };
        card.Closed += (_, _) =>
        {
            var opened = form.IsVaultUnlocked;
            form.Dispose();

            if (!ReferenceEquals(_card, card))
            {
                return;
            }

            _card = null;
            _cardSession = null;

            if (opened)
            {
                AskNext();
            }
            else
            {
                Waiting()?.RefuseBrowserUnlock();
            }
        };
        _card = card;
        _cardSession = session;
        card.ShowOver(replaced);
        replaced?.Close();
    }

    private void AskNext()
    {
        if (Waiting()?.Next(vault => Locked(vault) is not null) is { } next)
        {
            Ask(next.Vault, next.WakesTheUnlock);
        }
    }

    // Closed as no longer the card, so its going refuses nothing.
    private void CloseForWindow()
    {
        var card = _card;
        _card = null;
        _cardSession = null;
        card?.Finish();
    }
}
