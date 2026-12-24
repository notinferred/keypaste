using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Keypaste.Core;

namespace Keypaste.Desktop.Clipboard;

/// <summary>
/// The window's clipboard, and the one place in this app that reads one.
/// </summary>
/// <remarks>
/// <para>
/// <b>The secret markers are the reason this is not a subprocess.</b> Windows Clipboard History and
/// Cloud Clipboard keep a copy of everything copied, which clearing does not remove. A
/// clipboard owner can opt out by putting three well-known formats on the data object, and
/// <c>clip.exe</c> has no way to express them, so <c>keypaste get</c> cannot. This can, and does,
/// and on the same item asks macOS pasteboard managers and KDE's Klipper to keep no copy.
/// </para>
/// <para>
/// <b>All of it in one <c>SetDataAsync</c>.</b> The history service acts on the notification
/// raised when the clipboard closes, so a second pass to add the markers arrives after the copy has
/// already been recorded. One call, or the opt-out is theatre.
/// </para>
/// <para>
/// <b>What this closes and what it does not.</b> It closes first-party Clipboard History and Cloud
/// Clipboard, and asks the managers that honour the nspasteboard.org types or Klipper's hint to skip
/// the value. Other managers decide independently, RDP or Citrix redirection hands the value to
/// another machine's history, and no marker stops a process reading the clipboard. THREATS.md T-19
/// says so in those words.
/// </para>
/// <para>
/// <b>This file is the only place a clipboard string enters this process.</b>
/// Avalonia's clipboard has <c>TryGetTextAsync</c>, which is exactly the member
/// <c>Keypaste.Cli.Clipboard.IClipboard</c> refused to declare. Only a paste needs it, and it hands
/// nothing on: the characters go straight into the caller's buffer through
/// <see cref="SecretInput.Accept"/>, and the reference is dropped in the method that made it. The
/// app's <c>BannedSymbols.txt</c> refuses <c>TryGetTextAsync</c> anywhere else.
/// </para>
/// </remarks>
internal sealed class AvaloniaClipboard(Func<IClipboard?> system, Func<Task<IClipboardHold?>>? hold = null) : IAppClipboard
{
    // Avalonia answers with the newest transfer even when its write failed and the system still holds an earlier copy.
    private static readonly ConditionalWeakTable<IAsyncDataTransfer, object> _neverLanded = [];

    private static readonly ConditionalWeakTable<IClipboard, Turns> _turns = [];

    // Weak, since Avalonia holds the transfer for as long as its copy is there, and this must not hold the secret longer.
    private readonly WeakReference<IAsyncDataTransfer?> _landed = new(null);

    /// <param name="topLevel">The window whose clipboard this is, asked for at each use, since a closed window has none.</param>
    internal AvaloniaClipboard(TopLevel topLevel)
        : this(() => topLevel.Clipboard, topLevel.TryGetPlatformHandle()?.HandleDescriptor == "HWND"
            ? () => WindowsClipboardHold.TryAsync(topLevel.TryGetPlatformHandle()?.Handle ?? 0)
            : null)
    {
    }

    /// <summary>The formats that ask clipboard monitors and managers to skip a secret, each with what it holds.</summary>
    /// <remarks>
    /// <para>
    /// The Windows names are the registered clipboard format names, spelled exactly. KeePassXC
    /// shipped one of these with a trailing space for three releases, which is the kind of
    /// defect no review catches in a string literal — <c>SecretMarkerTests</c> is why this
    /// one will not last three releases. Four zero bytes are the documented "no" for
    /// CanIncludeInClipboardHistory and CanUploadToCloudClipboard, a DWORD of zero; the
    /// monitor-processing format is read for presence rather than content.
    /// </para>
    /// <para>
    /// The two nspasteboard.org types are read for presence, so each holds nothing: KeePassXC puts
    /// the secret itself in ConcealedType, which a manager that stores what it skips would keep.
    /// Klipper reads <c>x-kde-passwordManagerHint</c> for the word <c>secret</c>. A platform that
    /// does not know a name never asks for it, so each costs nothing elsewhere.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<(string Name, byte[] Content)> SecretMarkers =>
    [
        ("ExcludeClipboardContentFromMonitorProcessing", new byte[4]),
        ("CanIncludeInClipboardHistory", new byte[4]),
        ("CanUploadToCloudClipboard", new byte[4]),
        ("org.nspasteboard.ConcealedType", []),
        ("org.nspasteboard.TransientType", []),
        ("x-kde-passwordManagerHint", "secret"u8.ToArray()),
    ];

    /// <inheritdoc/>
    public Task<bool> TrySetSecretAsync(string secret)
    {
        var item = DataTransferItem.CreateText(secret);

        foreach (var (name, content) in SecretMarkers)
        {
            item.Set(DataFormat.CreateBytesPlatformFormat(name), content);
        }

        return system() is { } clipboard ? InTurnAsync(clipboard, () => SetAsync(clipboard, item)) : Task.FromResult(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Text still waiting its turn gives way to newer text, which would replace it at once. Written in turn, each could be tried for a second and
    /// land over what the person copied elsewhere meanwhile. Only text gives way: a secret and a clear always have their turn.
    /// </remarks>
    public Task<bool> TrySetPlainAsync(string text)
    {
        if (system() is not { } clipboard)
        {
            return Task.FromResult(false);
        }

        var turns = _turns.GetOrCreateValue(clipboard);
        var asked = ++turns.TextsAsked;
        return InTurnAsync(clipboard, () => asked == turns.TextsAsked ? SetAsync(clipboard, DataTransferItem.CreateText(text)) : Task.FromResult(false));
    }

    private async Task<bool> SetAsync(IClipboard clipboard, DataTransferItem item)
    {
        using var transfer = new DataTransfer();
        transfer.Add(item);

        try
        {
            await clipboard.SetDataAsync(transfer).ConfigureAwait(true);
            _landed.SetTarget(transfer);
            return true;
        }
        catch (Exception e) when (IsUnreachable(e))
        {
            _neverLanded.Add(transfer, string.Empty);
            return false;
        }
    }

    /// <summary>Waits for the write, question or clear under way on Windows, of any window's.</summary>
    /// <remarks>
    /// Avalonia tries a write for about a second while another program holds the clipboard, and already names that copy the newest. A question
    /// meanwhile would take the secret still there for somebody else's, and a clear would make Avalonia forget the copy that then lands. macOS
    /// refuses no write, and X11 has taken the copy before its write ends, which can wait on a clipboard manager that never answers.
    /// </remarks>
    private async Task<T> InTurnAsync<T>(IClipboard clipboard, Func<Task<T>> use)
    {
        if (hold is null)
        {
            return await use().ConfigureAwait(true);
        }

        var turns = _turns.GetOrCreateValue(clipboard);
        await turns.WaitAsync().ConfigureAwait(true);

        try
        {
            return await use().ConfigureAwait(true);
        }
        finally
        {
            turns.Release();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Avalonia gives back the transfer it was handed only while the system says that copy is the current one: macOS by the
    /// pasteboard's change count, Windows by <c>OleIsCurrentClipboard</c>, X11 by which window owns the selection. Windows'
    /// clipboard sequence number would not do, since it also moves when somebody first pastes the copy.
    /// </remarks>
    public Task<bool?> IsStillOursAsync() =>
        system() is { } clipboard ? InTurnAsync(clipboard, () => AskAsync(clipboard)) : Task.FromResult<bool?>(null);

    private async Task<bool?> AskAsync(IClipboard clipboard)
    {
        try
        {
            var current = await clipboard.TryGetInProcessDataAsync().ConfigureAwait(true);

            if (current is null)
            {
                return false;
            }

            return _neverLanded.TryGetValue(current, out _) ? null : _landed.TryGetTarget(out var landed) && ReferenceEquals(current, landed);
        }
        catch (Exception e) when (IsUnreachable(e))
        {
            return null;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The string Avalonia hands back cannot be wiped, which is the limit SECURITY.md already
    /// states for a pasted password — it arrives whole in one immutable string whichever way it
    /// gets here. This narrows how many objects hold it, not how long the characters live.
    /// </remarks>
    public async Task<PasteOutcome> TryPasteIntoAsync(SecretBuffer destination)
    {
        if (system() is not { } clipboard)
        {
            return PasteOutcome.Unavailable;
        }

        try
        {
#pragma warning disable RS0030 // Read only into the caller's buffer.
            var text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
#pragma warning restore RS0030
            return text is null ? PasteOutcome.Empty : SecretInput.Accept(text, destination);
        }
        catch (Exception e) when (IsUnreachable(e))
        {
            return PasteOutcome.Unavailable;
        }
    }

    /// <inheritdoc/>
    public async Task<PasteOutcome> TryPasteLinesIntoAsync(SecretBuffer destination)
    {
        if (system() is not { } clipboard)
        {
            return PasteOutcome.Unavailable;
        }

        try
        {
#pragma warning disable RS0030 // Read only into the caller's buffer.
            var text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
#pragma warning restore RS0030
            return text is null ? PasteOutcome.Empty : SecretInput.AcceptLines(text, destination);
        }
        catch (Exception e) when (IsUnreachable(e))
        {
            return PasteOutcome.Unavailable;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Avalonia's own clear forgets whose copy is there even when Windows refuses it, and so could not be tried again. On Windows this holds
    /// the clipboard instead, and nothing can be copied between the question and the clear. macOS and X11 have no hold and refuse no clear.
    /// </remarks>
    public Task<bool> TryClearAsync() =>
        system() is { } clipboard ? InTurnAsync(clipboard, () => ClearAsync(clipboard)) : Task.FromResult(false);

    private async Task<bool> ClearAsync(IClipboard clipboard)
    {
        try
        {
            if (hold is null)
            {
                await clipboard.ClearAsync().ConfigureAwait(true);
                return true;
            }

            using var held = await hold().ConfigureAwait(true);

            if (held is null)
            {
                return false;
            }

            if (await AskAsync(clipboard).ConfigureAwait(true) is not false)
            {
                held.Empty();

                // Asked once more, Avalonia lets go of the secret it kept for this copy.
                await AskAsync(clipboard).ConfigureAwait(true);
            }

            return true;
        }
        catch (Exception e) when (IsUnreachable(e))
        {
            return false;
        }
    }

    // Windows answers a clipboard another program holds open with a COMException.
    private static bool IsUnreachable(Exception e) =>
        e is PlatformNotSupportedException or InvalidOperationException or TimeoutException or ExternalException;

    /// <summary>Whose turn it is at one clipboard, and how many texts it was asked to take.</summary>
    private sealed class Turns() : SemaphoreSlim(1)
    {
        internal long TextsAsked { get; set; }
    }
}
