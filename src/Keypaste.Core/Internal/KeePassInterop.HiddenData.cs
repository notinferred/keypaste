namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>One of keypaste's values in the database's own custom data, in the file's Meta, or null.</summary>
    internal string? ReadDatabaseData(string key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _database.CustomData.Get(key);
    }

    /// <summary>Sets one of keypaste's values in the database's own custom data, dated now as KDBX 4.1 dates each item, or removes it for null.</summary>
    internal void WriteDatabaseData(string key, string? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (value is null)
        {
            _database.CustomData.Remove(key);
        }
        else
        {
            _database.CustomData.Set(key, value);
        }
    }

    /// <summary>One of keypaste's values in the custom data of the one entry with this name, or null when it or the entry is absent.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal string? ReadEntryData(EntryName name, string key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name)?.Entry.CustomData.Get(key);
    }

    /// <summary>Sets one of keypaste's values in the entry's custom data, or removes it for null, as one edit with one history revision.</summary>
    /// <returns>0 when there is no such entry or it already holds that value, otherwise 1.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int WriteEntryData(EntryName name, string key, string? value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || found.Entry.CustomData.Get(key) == value)
        {
            return 0;
        }

        KeepRevision(found.Entry);

        if (value is null)
        {
            found.Entry.CustomData.Remove(key);
        }
        else
        {
            found.Entry.CustomData.Set(key, value);
        }

        MarkEdited(found.Entry);
        return 1;
    }
}
