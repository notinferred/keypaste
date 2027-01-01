using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;

namespace Keypaste.Core.Tests;

/// <summary>
/// An edit by another KeePass program, through KeePassLib directly: a revision of the entry as it was,
/// then the change, written at the time given, as a phone app or KeePassXC saves one.
/// </summary>
internal static class ForeignEdit
{
    /// <summary>Edits the one entry titled <paramref name="title"/> and saves the file.</summary>
    internal static void Apply(string path, string masterPassword, string title, DateTime at, Action<PwEntry> edit) =>
        InFile(path, masterPassword, database =>
        {
            var entry = Single(database, title);
            entry.CreateBackup(database);
            edit(entry);
            entry.LastModificationTime = at;
        });

    /// <summary>Turns on the file's own setting to protect every item's notes, which decides over each item's flag whenever the file is saved.</summary>
    internal static void ProtectNotes(string path, string masterPassword) =>
        InFile(path, masterPassword, database => database.MemoryProtection.ProtectNotes = true);

    /// <summary>Saves a copy of an entry beside it under its UUID, which KeePass's format forbids and a file can still hold.</summary>
    internal static void CloneKeepingItsUuid(string path, string masterPassword, string title, string twinTitle, string twinPassword) =>
        InFile(path, masterPassword, database =>
        {
            var original = Single(database, title);
            var twin = original.CloneDeep();
            twin.Strings.Set(PwDefs.TitleField, new ProtectedString(false, twinTitle));
            twin.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, twinPassword));
            original.ParentGroup.AddEntry(twin, true);
        });

    /// <summary>Raises the memory the file's key takes past what KeePassLib derives with, which fails before any is taken; KeePassXC allows more.</summary>
    internal static void NeedMoreMemory(string path)
    {
        var bytes = File.ReadAllBytes(path);
        ReadOnlySpan<byte> memory = [5, 1, 0, 0, 0, (byte)'M', 8, 0, 0, 0];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(bytes.AsSpan().IndexOf(memory) + memory.Length), 4UL << 30);
        var end = 12;

        for (var id = -1; id != 0;)
        {
            id = bytes[end];
            end += 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(end + 1));
        }

        SHA256.HashData(bytes.AsSpan(0, end), bytes.AsSpan(end));
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Moves the recycle bin into a top-level group, where another KeePass program can put it.</summary>
    internal static void MoveRecycleBinInto(string path, string masterPassword, string group) =>
        InFile(path, masterPassword, database =>
        {
            var bin = database.RootGroup.FindGroup(database.RecycleBinUuid, true);
            bin.ParentGroup.Groups.Remove(bin);
            database.RootGroup.Groups.Single(candidate => candidate.Name == group).AddGroup(bin, true);
        });

    private static PwEntry Single(PwDatabase database, string title) =>
        database.RootGroup.GetEntries(true).Single(candidate => candidate.Strings.ReadSafe(PwDefs.TitleField) == title);

    /// <summary>Reads the file through KeePassLib, as another KeePass program sees it, without saving it.</summary>
    internal static T Read<T>(string path, string masterPassword, Func<PwDatabase, T> read)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(masterPassword), false));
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

    /// <summary>Opens the file, runs <paramref name="work"/> on it and saves it, as another KeePass program does.</summary>
    internal static void InFile(string path, string masterPassword, Action<PwDatabase> work)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(masterPassword), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            work(database);
            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }
}
