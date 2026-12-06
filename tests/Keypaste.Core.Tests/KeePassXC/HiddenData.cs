using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// The custom data <see cref="IdentityStorageTests"/> writes and reads in a vault file, through KeePassLib directly, since keypaste
/// itself keeps no project data there: the database's own, the root group's and one item's.
/// </summary>
internal static class HiddenData
{
    /// <summary>One value of the database's own custom data, in the file's Meta, or null.</summary>
    internal static string? ReadDatabase(string path, string key) => Read(path, database => database.CustomData.Get(key));

    /// <summary>Sets one value of the database's own custom data, dated now as KDBX 4.1 dates each item, and saves the file.</summary>
    internal static void WriteDatabase(string path, string key, string value) =>
        ForeignEdit.InFile(path, KeePassXcCli.Password, database => database.CustomData.Set(key, value));

    /// <summary>One value of the root group's custom data, or null.</summary>
    internal static string? ReadRoot(string path, string key) => Read(path, database => database.RootGroup.CustomData.Get(key));

    /// <summary>Sets one value of the root group's custom data and saves the file.</summary>
    internal static void WriteRoot(string path, string key, string value) =>
        ForeignEdit.InFile(path, KeePassXcCli.Password, database => database.RootGroup.CustomData.Set(key, value));

    /// <summary>One value of the custom data of the one item with this name, or null.</summary>
    internal static string? ReadEntry(string path, EntryName name, string key) => Read(path, database => Find(database, name).CustomData.Get(key));

    /// <summary>Sets one value of the item's custom data as one edit, its earlier version kept in its history, and saves the file.</summary>
    internal static void WriteEntry(string path, EntryName name, string key, string value) =>
        ForeignEdit.InFile(path, KeePassXcCli.Password, database =>
        {
            var entry = Find(database, name);
            entry.CreateBackup(database);
            entry.CustomData.Set(key, value);

            // A later second than the version kept, as KeePassXC's merge tells versions apart by the second.
            var later = entry.LastModificationTime.AddSeconds(1);
            entry.LastModificationTime = later > DateTime.UtcNow ? later : DateTime.UtcNow;
        });

    /// <summary>Opens the file, reads from it and closes it without saving.</summary>
    private static string? Read(string path, Func<PwDatabase, string?> read)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(KeePassXcCli.Password), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            return read(database);
        }
        finally
        {
            database.Close();
        }
    }

    private static PwEntry Find(PwDatabase database, EntryName name) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == name.Title && PathOf(entry.ParentGroup) == name.GroupPath);

    private static string PathOf(PwGroup group)
    {
        List<string> names = [];

        for (var current = group; current.ParentGroup is not null; current = current.ParentGroup)
        {
            names.Insert(0, current.Name);
        }

        return string.Join('/', names);
    }
}
