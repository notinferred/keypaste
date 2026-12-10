namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>One of keypaste's values in the root group's custom data, which KeePassXC keeps and ignores, or null.</summary>
    internal string? ReadRootData(string key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _database.RootGroup.CustomData.Get(key);
    }

    /// <summary>Sets one of keypaste's values in the root group's custom data, or removes it for null, dating the root group so a merge keeps the newer.</summary>
    internal void WriteRootData(string key, string? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (value is null)
        {
            _database.RootGroup.CustomData.Remove(key);
        }
        else
        {
            _database.RootGroup.CustomData.Set(key, value);
        }

        Touch(_database.RootGroup, parents: false);
    }
}
