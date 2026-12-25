using Keypaste.Core;
using Keypaste.Desktop.Clipboard;

namespace Keypaste.Desktop.Tests.Clipboard;

/// <summary>
/// An in-memory clipboard whose every operation completes synchronously.
/// </summary>
/// <remarks>
/// Completing synchronously is what makes the fire-and-forget paths — the deadline tick and
/// <c>Dispose</c> — assertable on the line after they happen, rather than needing a delay nobody
/// can bound.
/// </remarks>
internal sealed class FakeClipboard : IAppClipboard
{
    private bool _ours;

    /// <summary>What is on it. A test reads this; production code has no equivalent.</summary>
    internal string? Content { get; private set; }

    internal bool ContentWasSetAsASecret { get; private set; }

    internal int ClearCount { get; private set; }

    internal int SetCount { get; private set; }

    /// <summary>Forced failure, for the no-clipboard path.</summary>
    internal bool SetFails { get; set; }

    /// <summary>Forced failure of a paste's read.</summary>
    internal bool ReadFails { get; set; }

    /// <summary>A system that can't say whose copy the clipboard holds, for the fail-closed branch.</summary>
    internal bool CannotTell { get; set; }

    /// <summary>How many times something asked this clipboard for its contents.</summary>
    /// <remarks>
    /// So "that field never read the clipboard" is assertable as a fact rather than inferred from
    /// a buffer that stayed empty, which a field with a broken binding would also produce.
    /// </remarks>
    internal int ReadCount { get; private set; }

    /// <summary>Puts text on the clipboard the way some other program would have.</summary>
    /// <remarks>
    /// Not <see cref="TrySetSecretAsync"/>, which records the secret markers keypaste sets on
    /// its own writes. A paste test wants the clipboard as somebody else left it.
    /// </remarks>
    internal void Plant(string text)
    {
        Content = text;
        ContentWasSetAsASecret = false;
        _ours = false;
    }

    public Task<bool> TrySetSecretAsync(string secret)
    {
        if (SetFails)
        {
            return Task.FromResult(false);
        }

        Content = secret;
        ContentWasSetAsASecret = true;
        _ours = true;
        SetCount++;
        return Task.FromResult(true);
    }

    public Task<bool> TrySetPlainAsync(string text)
    {
        if (SetFails)
        {
            return Task.FromResult(false);
        }

        Content = text;
        ContentWasSetAsASecret = false;
        _ours = true;
        SetCount++;
        return Task.FromResult(true);
    }

    public Task<bool?> IsStillOursAsync() => Task.FromResult<bool?>(CannotTell ? null : _ours);

    /// <remarks>
    /// It defers to <see cref="SecretInput.Accept"/> rather than appending <see cref="Content"/>
    /// itself. A fake with its own idea of what a paste may contain would let every test about
    /// trailing newlines and control characters pass against a rule the shipped app does not have.
    /// </remarks>
    public Task<PasteOutcome> TryPasteIntoAsync(SecretBuffer destination)
    {
        ReadCount++;

        return Task.FromResult(ReadFails
            ? PasteOutcome.Unavailable
            : SecretInput.Accept(Content ?? string.Empty, destination));
    }

    public Task<PasteOutcome> TryPasteLinesIntoAsync(SecretBuffer destination)
    {
        ReadCount++;

        return Task.FromResult(ReadFails
            ? PasteOutcome.Unavailable
            : SecretInput.AcceptLines(Content ?? string.Empty, destination));
    }

    public Task<bool> TryClearAsync()
    {
        Content = null;
        _ours = false;
        ClearCount++;
        return Task.FromResult(true);
    }

    /// <summary>Simulates the user copying something else.</summary>
    internal void ReplaceExternally(string text)
    {
        Content = text;
        _ours = false;
    }
}
