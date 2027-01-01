using System.Collections.Concurrent;
using KeePassLib;

namespace Keypaste.Core.Tests;

/// <summary>
/// Stops the upgrade of a file it marked, on whatever thread and whatever else asks for the time: KeePassLib tells of each group marked changed,
/// which a first upgrade does to the root as it writes the format version.
/// </summary>
internal sealed class FailingTouch : IDisposable
{
    /// <summary>What it throws with, which nothing may show.</summary>
    internal const string Message = "SENTINEL-NO-TOUCH";

    private const string _mark = "keypaste-tests.failing-touch";

    // KeePassLib tells the whole process, where other tests change groups too.
    private static readonly ConcurrentDictionary<string, FailingTouch> _marked = new(StringComparer.Ordinal);

    private readonly string _id = Guid.NewGuid().ToString("N");
    private volatile bool _fails = true;

    static FailingTouch() => PwGroup.GroupTouched += (group, _) =>
    {
        if (((PwGroup)group!).CustomData.Get(_mark) is { } id && _marked.TryGetValue(id, out var mine) && mine._fails)
        {
            throw new InvalidOperationException(Message);
        }
    };

    internal FailingTouch() => _marked[_id] = this;

    /// <summary>Whether the upgrade of a file it marked is stopped.</summary>
    internal bool Fails { set => _fails = value; }

    /// <summary>Marks a vault's root.</summary>
    internal void Mark(PwDatabase database) => database.RootGroup.CustomData.Set(_mark, _id);

    public void Dispose() => _marked.TryRemove(_id, out _);
}
