using Keypaste.Core.Audit;
using Keypaste.Core.Home;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Signs this vault's records while unlocked and checks the saved checkpoint at unlock. A save can leave that checkpoint unchanged.
/// A vault without an audit key gets one at its next save. Until then its lines are unsigned.
/// </summary>
/// <remarks>
/// Every writer of the log in this process signs through <see cref="AuditSigners"/>, so a line about this vault that another
/// screen writes, such as a share link made, is signed too. Only a key the vault's file holds signs, so a line is never
/// signed with a key a failed save would lose.
/// </remarks>
internal sealed class AuditSigning
{
    private readonly Lock _gate = new();
    private readonly Func<AuditLog?> _audit;
    private readonly Func<Vault?> _vault;
    private readonly VaultIdentity _identity;
    private readonly SessionLifetime _lifetime;
    private readonly Func<Vault, bool> _beforeSave;
    private readonly TaskCompletionSource _checked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _logPath;
    private AuditCheckpointKey? _key;
    private IDisposable? _registration;
    private string? _registeredAt;
    private int _marked;
    private bool _sealed;
    private int _check = -1;
    private volatile bool _acknowledged;

    internal AuditSigning(Func<AuditLog?> audit, Func<Vault?> vault, VaultIdentity identity, string? auditPath, SessionLifetime lifetime)
    {
        _audit = audit;
        _vault = vault;
        _identity = identity;
        _logPath = auditPath;
        _lifetime = lifetime;
        _beforeSave = Saving;
    }

    /// <summary>What the check at unlock found, or null while it runs.</summary>
    internal AuditAnchorCheck? AnchorCheck => Volatile.Read(ref _check) is var check and >= 0 ? (AuditAnchorCheck)check : null;

    /// <summary>Completes once the check at unlock has run.</summary>
    internal Task Checked => _checked.Task;

    /// <summary>Lets the next save keep the log in use as the vault's anchor after a failed check, as the person chose.</summary>
    internal void Acknowledge() => _acknowledged = true;

    /// <summary>Starts signing for the unlocked vault as far as it holds a key, and checks the log against its anchor off this thread.</summary>
    internal void Start()
    {
        AuditAnchor? kept = null;
        AuditCheckpointKey? key = null;

        try
        {
            if (_vault() is { } open)
            {
                open.AddBeforeEachSave(_beforeSave);

                if (_logPath is { } path)
                {
                    kept = AuditAnchor.Read(open, Home(path));
                    key = AuditCheckpoint.SavedKeyOf(open) is { } saved ? new AuditCheckpointKey(saved, _identity.Key) : null;
                    if (key is null)
                    {
                        Register(path);
                    }
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Locked as it unlocked.
        }

        if (key is not null)
        {
            Watched();
        }

        var log = _logPath;
        _ = Task.Run(() =>
        {
            try
            {
                Volatile.Write(ref _check, (int)(log is null ? AuditAnchorCheck.None : Check(log, kept, key)));
            }
            finally
            {
                if (key is not null)
                {
                    CryptographicOperations.ZeroMemory(key.Key);
                }

                _checked.TrySetResult();
            }
        });
    }

    /// <summary>The owner's log, whose lines about this vault are signed once the vault's file holds its key.</summary>
    internal AuditLog? Watched()
    {
        var log = _audit();

        if (log is not null)
        {
            Prepare(log);
        }

        return log;
    }

    /// <summary>Writes the signed marker that the vault locked, then stops signing; a line about it written later says it is unsigned.</summary>
    internal void Seal()
    {
        if (Volatile.Read(ref _marked) == 1 && _audit() is { } log)
        {
            log.TryAppend(AuditLineSignature.Marker(AuditLineSignature.LockedTool, _identity.Key, _lifetime.Id), out _);
        }

        lock (_gate)
        {
            if (_sealed)
            {
                return;
            }

            _sealed = true;
            _registration?.Dispose();
            _registration = null;

            if (_key is not null)
            {
                CryptographicOperations.ZeroMemory(_key.Key);
            }
        }

        try
        {
            _vault()?.RemoveBeforeEachSave(_beforeSave);
        }
        catch (ObjectDisposedException)
        {
            // Already gone with the lock.
        }
    }

    private static string Home(string log) => Path.GetDirectoryName(Path.GetFullPath(log)) ?? log;

    private static AuditAnchorCheck Check(string log, AuditAnchor? kept, AuditCheckpointKey? key)
    {
        if (kept is null)
        {
            return AuditAnchorCheck.None;
        }

        if (!File.Exists(log))
        {
            return AuditAnchorCheck.Missing;
        }

        var report = AuditChainVerifier.Verify(log, null, key is null ? [] : [key], kept);
        return report.Verdict == AuditChainVerdict.Unreadable ? AuditAnchorCheck.None : report.AnchorCheck;
    }

    /// <summary>What each save of the vault writes: a key when it holds none, and the anchor while the log still reaches the last one or the person kept it.</summary>
    private bool Saving(Vault saving)
    {
        var wrote = AuditCheckpoint.WriteNewKey(saving);

        if (_logPath is not { } log)
        {
            return wrote;
        }

        var refused = AuditAnchor.Write(saving, Home(log), log, _acknowledged, out var anchored);

        if (AuditText.Fails(refused))
        {
            // The same warning the check at unlock raises: the anchor stays where it was until the person keeps this log.
            Volatile.Write(ref _check, (int)refused);
        }
        else if (anchored)
        {
            _acknowledged = false;
        }

        return wrote | anchored;
    }

    /// <summary>Signs once the vault's file holds its key, and writes the signed marker that the vault is unlocked.</summary>
    /// <remarks>The vault is read outside the gate, which the vault's owner may be waiting on while it holds its own.</remarks>
    private void Prepare(AuditLog log)
    {
        bool fetch;

        lock (_gate)
        {
            if (_sealed)
            {
                return;
            }

            _logPath ??= log.Path;
            fetch = _key is null;
        }

        var key = fetch ? Key() : null;

        lock (_gate)
        {
            if (key is not null && (_sealed || _key is not null))
            {
                CryptographicOperations.ZeroMemory(key.Key);
                key = null;
            }

            if (_sealed)
            {
                return;
            }

            _key ??= key;
            Register(log.Path);

            if (_key is null)
            {
                return;
            }
        }

        if (Interlocked.CompareExchange(ref _marked, 1, 0) == 0
            && !log.TryAppend(AuditLineSignature.Marker(AuditLineSignature.UnlockedTool, _identity.Key, _lifetime.Id), out _))
        {
            Volatile.Write(ref _marked, 0);
        }
    }

    private void Register(string path)
    {
        if (!string.Equals(_registeredAt, path, StringComparison.Ordinal))
        {
            _registration?.Dispose();
            _registration = AuditSigners.Register(path, _identity.Key, Signer, () => _lifetime.RulesWrite.KeptAccessId(_identity.Key));
            _registeredAt = path;
        }
    }

    /// <summary>A copy of the key for one line, which the writer zeroes once it is written, or null before the first save.</summary>
    /// <exception cref="ObjectDisposedException">Lock took away a key that would have signed this line.</exception>
    private AuditCheckpointKey? Signer()
    {
        lock (_gate)
        {
            if (_key is null)
            {
                return null;
            }

            ObjectDisposedException.ThrowIf(_sealed, this);
            return new AuditCheckpointKey((byte[])_key.Key.Clone(), _key.Vault);
        }
    }

    /// <summary>The key the open vault's file holds, keeping the vault's saves writing the key and anchor.</summary>
    private AuditCheckpointKey? Key()
    {
        try
        {
            if (_vault() is not { } open)
            {
                return null;
            }

            open.AddBeforeEachSave(_beforeSave);
            return AuditCheckpoint.SavedKeyOf(open) is { } saved ? new AuditCheckpointKey(saved, _identity.Key) : null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }
}
