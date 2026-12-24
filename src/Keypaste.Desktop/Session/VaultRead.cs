using Keypaste.Core;
using Keypaste.Core.HardwareKeys;

namespace Keypaste.Desktop.Session;

/// <summary>
/// One read of the open vault, borrowed from <see cref="AppVaultSession.Read"/>: the copy it started with stays open
/// until it is disposed, or for <see cref="VaultReads.FinishWithin"/> after a lock or a merge lets go of that copy.
/// </summary>
/// <remarks>Disposing it twice returns it once.</remarks>
internal sealed class VaultRead : IDisposable
{
    private readonly VaultReads? _reads;
    private int _returned;

    private VaultRead(VaultReads? reads) => _reads = reads;

    /// <summary>A read of a locked session, holding no vault.</summary>
    internal static VaultRead Locked { get; } = new(null);

    /// <summary>The copy this read borrowed, or <see langword="null"/> when the session was locked.</summary>
    internal Vault? Vault => _reads?.Vault;

    internal static VaultRead Of(VaultReads reads) => new(reads);

    public void Dispose()
    {
        if (_reads is not null && Interlocked.Exchange(ref _returned, 1) == 0)
        {
            _reads.Return();
        }
    }
}

/// <summary>
/// One open copy of a vault and the reads borrowing it: the session holds it while it is the open copy, and once a lock
/// or a merge lets go of it, it is disposed when the last read returns, or after <see cref="FinishWithin"/>, whichever is first.
/// </summary>
/// <remarks>
/// Nothing waits for it: the copy is disposed on the thread of the last read to return, or on the clock's, so a reader
/// can neither hold a lock open nor block whoever locks.
/// </remarks>
internal sealed class VaultReads(Vault vault)
{
    /// <summary>How long a copy let go of stays open for the reads already under way.</summary>
    internal static readonly TimeSpan FinishWithin = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();

    // The session's own hold counts as one.
    private int _holds = 1;
    private bool _closed;
    private ITimer? _deadline;
    private ITimer? _limit;
    private HardwareKey? _hardwareKey;

    private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Vault Vault => vault;

    /// <summary>Completes once the copy is closed, and its key with it.</summary>
    internal Task Closed => _closing.Task;

    /// <summary>Borrows the copy for a read. Call only while the session holds it, under the session's gate.</summary>
    internal VaultRead Borrow()
    {
        lock (_gate)
        {
            _holds++;
        }

        return VaultRead.Of(this);
    }

    /// <summary>Closes the copy after <paramref name="limit"/> at the latest, whatever still holds or saves it, and with it the hardware key's last answer.</summary>
    /// <param name="limit">How long a lock keeps the copy for what it left to save.</param>
    /// <param name="clock">The clock the limit runs on.</param>
    /// <param name="hardwareKey">The key the copy is saved with, or null.</param>
    internal void CloseWithin(TimeSpan limit, TimeProvider clock, HardwareKey? hardwareKey)
    {
        lock (_gate)
        {
            _hardwareKey = hardwareKey;
            _limit = clock.CreateTimer(_ => Close(), null, limit, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Lets go of the session's hold, so the copy closes once the reads under way return, or after <see cref="FinishWithin"/>.</summary>
    /// <param name="clock">The clock the deadline runs on.</param>
    internal void LetGo(TimeProvider clock)
    {
        lock (_gate)
        {
            if (--_holds > 0)
            {
                _deadline = clock.CreateTimer(_ => Close(), null, FinishWithin, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        Close();
    }

    internal void Return()
    {
        lock (_gate)
        {
            if (--_holds > 0)
            {
                return;
            }
        }

        Close();
    }

    /// <summary>Closes the copy now, whatever still holds it.</summary>
    internal void Close()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _deadline?.Dispose();
            _deadline = null;
            _limit?.Dispose();
            _limit = null;
        }

        vault.Dispose();
        _hardwareKey?.Dispose();
        _closing.SetResult();
    }
}
