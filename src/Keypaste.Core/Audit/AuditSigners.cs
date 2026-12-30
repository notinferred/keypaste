using Keypaste.Core.Home;

namespace Keypaste.Core.Audit;

/// <summary>
/// The vaults unlocked in this process, by the log they write to. Every writer of that log here can include the
/// ID the vault's rules keep and sign with the audit key its file holds. Either can be absent.
/// </summary>
/// <remarks>
/// A line names the vault it concerns, so that vault's key signs it and no other vault's: one vault's key never vouches for
/// another vault's lines, and a line naming no vault, or a vault no owner here holds unlocked, says it is unsigned.
/// </remarks>
internal static class AuditSigners
{
    private static readonly Lock _gate = new();
    private static readonly Dictionary<(string Log, string Vault), Registration> _signers = [];

    /// <summary>Signs the lines naming <paramref name="vault"/> written to the log at <paramref name="log"/> with the key <paramref name="key"/> returns, until disposed.</summary>
    /// <param name="log">The log's path.</param>
    /// <param name="vault">The vault, as <see cref="VaultIdentity.Key"/>.</param>
    /// <param name="key">Returns the vault's audit key, null before it has one, or throws when it no longer can, which refuses the line.</param>
    /// <param name="id">The ID the rules keep now, since the person can confirm a move during this unlock.</param>
    internal static IDisposable Register(string log, string vault, Func<AuditCheckpointKey?> key, Func<string?>? id = null)
    {
        var at = (Path.GetFullPath(log), vault);
        var registration = new Registration(at, key, id);

        lock (_gate)
        {
            _signers[at] = registration;
        }

        return registration;
    }

    /// <summary>Who writes a line naming <paramref name="vault"/> in the log at <paramref name="log"/>, or null without an owner here.</summary>
    internal static Registration? For(string log, string? vault)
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

    internal sealed class Registration((string Log, string Vault) at, Func<AuditCheckpointKey?> key, Func<string?>? id) : IDisposable
    {
        internal string? VaultId => id?.Invoke();

        internal AuditCheckpointKey? Key() => key();

        public void Dispose()
        {
            lock (_gate)
            {
                if (_signers.TryGetValue(at, out var current) && ReferenceEquals(current, this))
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
    /// <summary>Names the open vault on a command's lines and signs them with the key its file holds, if any, until disposed.</summary>
    /// <param name="log">The log's path.</param>
    /// <param name="vault">The open vault.</param>
    /// <param name="identity">The vault as this home names it.</param>
    /// <param name="writing">The rules this command read at unlock, or null if it read none.</param>
    public static IDisposable WhileOpen(string log, Vault vault, VaultIdentity identity, Agents.RulesWrite? writing = null)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(identity);

        string? Id() => writing?.KeptAccessId(identity.Key);

        if (AuditCheckpoint.SavedKeyOf(vault) is not { } saved)
        {
            return AuditSigners.Register(log, identity.Key, () => null, Id);
        }

        var key = new AuditCheckpointKey(saved, identity.Key);
        var registration = AuditSigners.Register(log, identity.Key, () => key with { Key = (byte[])key.Key.Clone() }, Id);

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
