namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>When an entry was last changed, or null for one not here.</summary>
    internal DateTimeOffset? EntryModified(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? new DateTimeOffset(DateTime.SpecifyKind(found.Entry.LastModificationTime, DateTimeKind.Utc)) : null;
    }

    /// <summary>What changes whenever an entry is saved again, even twice within KeePass's one second, or null for one not here.</summary>
    internal string? EntryVersion(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{found.Entry.LastModificationTime.Ticks}.{found.Entry.LocationChanged.Ticks}.{found.Entry.History.UCount}")
            : null;
    }
}
