using System.Collections.Concurrent;
using Keypaste.Core;

namespace Keypaste.Desktop.Session;

/// <summary>The last reading of each vault that a write made as it ended, for the window to take in place of one of its own.</summary>
/// <typeparam name="T">What was read.</typeparam>
internal sealed class ReadsAhead<T>
    where T : class
{
    private readonly ConcurrentDictionary<AppVaultSession, ReadAhead<T>> _last = [];

    /// <summary>Reads a vault on the thread of the write that ended, keeping the last reading where the vault changed meanwhile.</summary>
    internal void Read(AppVaultSession session, Func<Vault, T> read)
    {
        if (session.Read<ReadAhead<T>?>(vault => ReadAhead<T>.Of(vault, read), null) is { } ahead)
        {
            _last[session] = ahead;
        }
    }

    /// <summary>A vault's last reading, or null.</summary>
    internal ReadAhead<T>? Of(AppVaultSession session) => _last.GetValueOrDefault(session);

    /// <summary>Lets go of a reading, and of none that came after it.</summary>
    internal void Drop(AppVaultSession session, ReadAhead<T> ahead) => _last.TryRemove(new(session, ahead));

    /// <summary>Lets go of a vault's reading.</summary>
    internal void Drop(AppVaultSession session) => _last.TryRemove(session, out _);

    /// <summary>Lets go of every reading.</summary>
    internal void Clear() => _last.Clear();

    /// <summary>Takes the reading that shows a change, and its mark with it, unless a write under way will read the vault as it ends.</summary>
    /// <param name="session">The vault.</param>
    /// <param name="changed">The vaults with a change to show, each with a number of its own for every change, so one that lands meanwhile stays marked.</param>
    /// <param name="ahead">The reading, good to show as it is even once the vault changes again; null where the window has to read.</param>
    /// <returns>Whether there is a change to show now.</returns>
    internal bool TryTake(AppVaultSession session, ConcurrentDictionary<AppVaultSession, long> changed, out ReadAhead<T>? ahead)
    {
        while (!session.IsReadingDue)
        {
            // Before the mark, or a save landing between them has its reading taken and its mark left.
            var last = Of(session);
            session.BeforeTaking?.Invoke();

            if (!changed.TryGetValue(session, out var change))
            {
                break;
            }

            ahead = last is not null && session.Read(vault => last.For(vault) is not null, false) ? last : null;

            // A write that landed since the first look reads the vault as it ends, and may have ended already.
            if (ahead is null && (session.IsReadingDue || !ReferenceEquals(Of(session), last)))
            {
                continue;
            }

            if (last is not null)
            {
                Drop(session, last);
            }

            changed.TryRemove(new(session, change));
            return true;
        }

        ahead = null;
        return false;
    }
}
