namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>When an entry was last changed, or null for one not here.</summary>
    internal DateTimeOffset? EntryModified(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? new DateTimeOffset(DateTime.SpecifyKind(found.Entry.LastModificationTime, DateTimeKind.Utc)) : null;
    }
}
