using Keypaste.Core.Browser;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>The app's one generator window, for whatever asked last: every place that needs a new value opens it here and says where the value goes.</summary>
/// <param name="preferences">Remembers the person's last settings on this device, or null to remember none.</param>
/// <param name="clock">What times the pause after a request takes another's place.</param>
internal sealed partial class Generators(DesktopPreferences? preferences = null, TimeProvider? clock = null) : ObservableObject
{
    /// <summary>How long Apply waits after the window opens for a page or a request takes another's place, so a press meant for what was there before never fills it.</summary>
    internal static readonly TimeSpan Settles = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long? _settlesFrom;

    internal DesktopPreferences? Preferences => preferences;

    /// <summary>What the window shows, or null while it is closed.</summary>
    [ObservableProperty]
    internal partial GeneratorWindowViewModel? Shown { get; private set; }

    /// <summary>The name of the vault a session keeps its values in while several are open, else null.</summary>
    internal Func<AppVaultSession, string?> VaultName { get; init; } = _ => null;

    /// <summary>Brings the app's own window forward, for what the generator opens in it.</summary>
    internal Action? ShowApp { get; init; }

    /// <summary>A value that was used or copied isn't in the generator history, and its window is gone or shows another.</summary>
    internal event Action<KeepFailure>? NotKept;

    internal void SayNotKept(KeepFailure failure) => NotKept?.Invoke(failure);

    /// <summary>Asks the open window to come forward as it is.</summary>
    internal event Action? CameForward;

    /// <summary>Whether Apply still waits because the person was in a browser or another request had the window a moment ago.</summary>
    internal bool IsSettling => _settlesFrom is { } at && _clock.GetElapsedTime(at) < Settles;

    internal void Open(GeneratorWindowViewModel opened)
    {
        var previous = Shown;
        _settlesFrom = previous is null && opened.Page is null ? null : _clock.GetTimestamp();
        Shown = opened;
        previous?.Dispose();
    }

    /// <summary>Opens the window for a page that asked in a browser. Its site is the browser's word, never the page's.</summary>
    /// <param name="page">The page's wait, which ends with the window or by itself.</param>
    /// <param name="session">The vault that keeps what is applied.</param>
    /// <param name="clipboard">The app's clipboard.</param>
    internal void OpenFor(PageGenerator page, AppVaultSession session, ClipboardCountdown clipboard)
    {
        ArgumentNullException.ThrowIfNull(page);

        var opened = new GeneratorWindowViewModel(
            this,
            clipboard,
            made => GeneratorHistoryViewModel.KeepAsync(session, made, null, pairing: page.Pairing),
            new GeneratorUse(
                new GeneratorPlace(page.Site, UseText.InVault(UseText.InBrowser(page.Browser), VaultName(session))) { IsSite = true },
                value => value.GeneratedHistoryIds?.LastOrDefault() is { } kept && page.TryApply(value.Compose(), kept))
            {
                Page = page,
                Saved = page.Limits.Start,
                Dropped = page.Close,
            })
        {
            Earlier = Shown is { Page: { Domain: var domain }, Uses: true } ? domain : null,
        };
        Open(opened);
        _ = TellOnceEndedAsync(page, opened);
    }

    private static async Task TellOnceEndedAsync(PageGenerator page, GeneratorWindowViewModel opened)
    {
        var why = await page.Ended.ConfigureAwait(true) switch
        {
            PageGeneratorEnd.Left => Strings.PageLeft,
            PageGeneratorEnd.Unrecorded => Strings.PageUnrecorded,
            PageGeneratorEnd.Outdated => UseText.UpdateIn(page.Browser),
            _ => null,
        };

        if (why is not null)
        {
            opened.LosePlace(page.Site, why);
        }
    }

    /// <summary>Brings the window forward unchanged where it is already open for this field, or for null where it is open with no place to fill.</summary>
    /// <returns>Whether it was.</returns>
    internal bool IsOpenFor(SecretField? target)
    {
        if (Shown is not { } shown || !(target is null ? shown.IsAlone : ReferenceEquals(shown.Target, target)))
        {
            return false;
        }

        CameForward?.Invoke();
        return true;
    }

    /// <summary>Closes the window if it still shows <paramref name="opened"/>, and forgets the value either way.</summary>
    internal void Close(GeneratorWindowViewModel? opened)
    {
        if (opened is not null && ReferenceEquals(Shown, opened))
        {
            Shown = null;
        }

        opened?.Dispose();
    }

    internal void Close() => Close(Shown);
}
