using Keypaste.Core;
using Keypaste.Desktop.Clipboard;

namespace Keypaste.Desktop.Tests.Clipboard;

/// <summary>
/// An in-memory clipboard whose operations can be held open, the way a real one is.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FakeClipboard"/> completes every call synchronously, which is what makes the
/// fire-and-forget paths assertable on the following line — and also what makes a whole class of
/// defect unreachable. `AvaloniaClipboard` awaits the windowing system; on Windows that can wait on
/// whichever process currently owns the clipboard. A lock, a quit or a second copy can happen
/// while that await is outstanding, and in the shipped app they did.
/// </para>
/// <para>
/// <b>The value lands when the hold is released, not when the call is entered.</b> A fixture that
/// wrote first and awaited afterwards would be modelling a write that had already happened, which
/// is the case that was never in doubt.
/// </para>
/// </remarks>
internal sealed class HeldClipboard : IAppClipboard
{
    private readonly List<TaskCompletionSource> _writes = [];
    private readonly List<TaskCompletionSource> _reads = [];
    private readonly List<TaskCompletionSource> _asks = [];
    private bool _ours;

    /// <summary>What is on it. A test reads this; production code has no equivalent.</summary>
    internal string? Content { get; private set; }

    internal bool ContentWasSetAsASecret { get; private set; }

    internal int ClearCount { get; private set; }

    internal int SetCount { get; private set; }

    internal bool SetFails { get; set; }

    /// <summary>Another program holds the clipboard open, so a clear leaves it as it is.</summary>
    internal bool ClearFails { get; set; }

    /// <summary>Forced failure of a paste's read.</summary>
    internal bool ReadFails { get; set; }

    /// <summary>A system that can't say whose copy the clipboard holds.</summary>
    internal bool CannotTell { get; set; }

    /// <summary>Whether a write should wait for <see cref="ReleaseWrites"/>.</summary>
    internal bool HoldWrites { get; set; }

    /// <summary>Whether a read should wait for <see cref="ReleaseReads"/>.</summary>
    internal bool HoldReads { get; set; }

    /// <summary>Whether <see cref="IsStillOursAsync"/> should wait for <see cref="ReleaseAsks"/>.</summary>
    internal bool HoldAsks { get; set; }

    /// <summary>How many writes are waiting to be released.</summary>
    internal int WritesInFlight => _writes.Count;

    /// <summary>How many reads are waiting to be released.</summary>
    internal int ReadsInFlight => _reads.Count;

    /// <summary>Lets every held write finish.</summary>
    internal void ReleaseWrites() => Release(_writes);

    /// <summary>Lets every held read finish.</summary>
    internal void ReleaseReads() => Release(_reads);

    /// <summary>Lets every held question about whose copy it is finish.</summary>
    internal void ReleaseAsks() => Release(_asks);

    /// <summary>Simulates the user copying something else.</summary>
    internal void ReplaceExternally(string text)
    {
        Content = text;
        ContentWasSetAsASecret = false;
        _ours = false;
    }

    public Task<bool> TrySetSecretAsync(string secret) => SetAsync(secret, secret: true);

    public Task<bool> TrySetPlainAsync(string text) => SetAsync(text, secret: false);

    public async Task<bool?> IsStillOursAsync()
    {
        await Held(_asks, HoldAsks).ConfigureAwait(true);

        return CannotTell ? null : _ours;
    }

    /// <remarks>
    /// Holdable, and for the paste path that is the whole point: it is what lets
    /// a test prove the keystroke's task is still outstanding while the clipboard has not answered,
    /// rather than inferring it from a buffer that happened to fill in time.
    /// </remarks>
    public async Task<PasteOutcome> TryPasteIntoAsync(SecretBuffer destination)
    {
        await Held(_reads, HoldReads).ConfigureAwait(true);

        return ReadFails
            ? PasteOutcome.Unavailable
            : SecretInput.Accept(Content ?? string.Empty, destination);
    }

    public async Task<PasteOutcome> TryPasteLinesIntoAsync(SecretBuffer destination)
    {
        await Held(_reads, HoldReads).ConfigureAwait(true);

        return ReadFails
            ? PasteOutcome.Unavailable
            : SecretInput.AcceptLines(Content ?? string.Empty, destination);
    }

    public async Task<bool> TryClearAsync()
    {
        await Held(_writes, HoldWrites).ConfigureAwait(true);

        if (ClearFails)
        {
            return false;
        }

        Content = null;
        ContentWasSetAsASecret = false;
        _ours = false;
        ClearCount++;
        return true;
    }

    private static void Release(List<TaskCompletionSource> waiting)
    {
        var held = waiting.ToArray();
        waiting.Clear();

        foreach (var one in held)
        {
            one.SetResult();
        }
    }

    private static Task Held(List<TaskCompletionSource> waiting, bool hold)
    {
        if (!hold)
        {
            return Task.CompletedTask;
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting.Add(gate);
        return gate.Task;
    }

    private async Task<bool> SetAsync(string text, bool secret)
    {
        await Held(_writes, HoldWrites).ConfigureAwait(true);

        if (SetFails)
        {
            return false;
        }

        Content = text;
        ContentWasSetAsASecret = secret;
        _ours = true;
        SetCount++;
        return true;
    }
}
