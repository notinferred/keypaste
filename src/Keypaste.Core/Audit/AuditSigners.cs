using Keypaste.Core.Home;

namespace Keypaste.Core.Audit;

/// <summary>
/// The vaults unlocked in this process whose owners sign the lines that concern them, by the log they write to, so every
/// writer of that log in the process signs a line naming one of them with that vault's audit key.
/// </summary>
/// <remarks>
/// A line names the vault it concerns, so that vault's key signs it and no other vault's: one vault's key never vouches for
/// another vault's lines, and a line naming no vault, or a vault no owner here holds unlocked, says it is unsigned.
/// </remarks>
internal static class AuditSigners
{
    private static readonly Lock _gate = new();
    private static readonly Dictionary<(string Log, string Vault), Func<AuditCheckpointKey>> _signers = [];

    /// <summary>Signs the lines naming <paramref name="vault"/> written to the log at <paramref name="log"/> with the key <paramref name="key"/> returns, until disposed.</summary>
    /// <param name="log">The log's path.</param>
    /// <param name="vault">The vault, as <see cref="VaultIdentity.Key"/>.</param>
    /// <param name="key">Returns the vault's audit key, or throws when it no longer can, which refuses the line.</param>
    internal static IDisposable Register(string log, string vault, Func<AuditCheckpointKey> key)
    {
        var at = (Path.GetFullPath(log), vault);

        lock (_gate)
        {
            _signers[at] = key;
        }

        return new Registration(at, key);
    }

    /// <summary>What signs a line naming <paramref name="vault"/> in the log at <paramref name="log"/>, or null when it says it is unsigned.</summary>
    internal static Func<AuditCheckpointKey>? For(string log, string? vault)
    {
        if (vault is null)
        {
            return null;
        }

        lock (_gate)
        {
            return _signers.GetValueOrDefault((log, vault));
        }
    }

    private sealed class Registration((string Log, string Vault) at, Func<AuditCheckpointKey> key) : IDisposable
    {
        public void Dispose()
        {
            lock (_gate)
            {
                if (_signers.TryGetValue(at, out var current) && ReferenceEquals(current, key))
                {
                    _signers.Remove(at);
                }
            }
        }
    }
}

/// <summary>Signing for a command that unlocks a vault itself, as the app's owner signs for its unlocked vault.</summary>
public static class VaultAuditSigning
{
    /// <summary>Signs the lines naming an open vault with the key its file holds until disposed, for a command that unlocks it itself; nothing when it holds none.</summary>
    /// <param name="log">The log's path.</param>
    /// <param name="vault">The open vault.</param>
    /// <param name="identity">The vault as this home names it.</param>
    public static IDisposable WhileOpen(string log, Vault vault, VaultIdentity identity)
    {
        if (AuditCheckpoint.SavedKeyOf(vault) is not { } saved)
        {
            return new Disposer(static () => { });
        }

        var key = new AuditCheckpointKey(saved, identity.Key);
        var registration = AuditSigners.Register(log, identity.Key, () => key with { Key = (byte[])key.Key.Clone() });

        return new Disposer(() =>
        {
            registration.Dispose();
            CryptographicOperations.ZeroMemory(key.Key);
        });
    }

    private sealed class Disposer(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
