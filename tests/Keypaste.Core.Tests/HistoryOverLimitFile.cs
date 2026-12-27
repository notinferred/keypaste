using System.Globalization;
using System.Text;
using System.Xml.Linq;
using KeePassLib;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault another program saved with more versions of an item than the vault's limits, the last of them written by a device whose clock
/// was behind: v0 at 10:00, v1 at 10:05, v2 at 09:00, and v3 current at 10:20, each version named by its username.
/// </summary>
internal static class HistoryOverLimitFile
{
    internal const string Password = "correct horse battery staple";

    internal static readonly EntryName Item = new("servers", "production");

    private static readonly DateTime _day = new(2026, 7, 25, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime[] _written = [_day.AddHours(10), _day.AddHours(10).AddMinutes(5), _day.AddHours(9), _day.AddHours(10).AddMinutes(20)];

    /// <summary>Writes the vault, over its limit of two versions, or with <paramref name="bySize"/> over 6 MiB of history.</summary>
    internal static void Write(string path, bool bySize)
    {
        WithoutLimits(path, bySize);
        Limit(path, bySize);
    }

    /// <summary>Writes the same vault with no limits, so every version is kept.</summary>
    internal static void WithoutLimits(string path, bool bySize)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(Password), false));
        PwDatabase database = new();

        try
        {
            database.New(IOConnectionInfo.FromPath(path), key);
            Argon2Kdf kdf = new(Argon2Type.D);
            var parameters = kdf.GetDefaultParameters();
            kdf.Randomize(parameters);
            parameters.SetUInt64(Argon2Kdf.ParamIterations, 1);
            parameters.SetUInt64(Argon2Kdf.ParamMemory, 1024 * 1024);
            database.KdfParameters = parameters;
            database.HistoryMaxItems = -1;
            database.HistoryMaxSize = -1;

            PwGroup servers = new(true, true, Item.GroupPath, PwIcon.Folder);
            database.RootGroup.AddGroup(servers, true);
            PwEntry entry = new(true, true);
            servers.AddEntry(entry, true);
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, Item.Title));

            if (bySize)
            {
                var bytes = new byte[2_500_000];
                new Random(1).NextBytes(bytes);
                entry.Binaries.Set("scan.bin", new ProtectedBinary(true, bytes));
            }

            for (var version = 0; version < _written.Length; version++)
            {
                if (version > 0)
                {
                    entry.CreateBackup(null);
                }

                entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, $"v{version.ToString(CultureInfo.InvariantCulture)}"));
                entry.LastModificationTime = _written[version];
            }

            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }

    /// <summary>Lowers the file's limits without dropping a version, as a program that leaves other items' history alone does.</summary>
    internal static void Limit(string path, bool bySize) =>
        ForeignXml.Edit(path, Password, xml => bySize
            ? xml.Replace("<HistoryMaxSize>-1<", "<HistoryMaxSize>6291456<", StringComparison.Ordinal)
            : xml.Replace("<HistoryMaxItems>-1<", "<HistoryMaxItems>2<", StringComparison.Ordinal));

    /// <summary>The versions in the file itself, in the order written, read from its XML so nothing trims them.</summary>
    internal static IReadOnlyList<string> VersionsIn(string path, string title = "production")
    {
        var copy = path + ".read";
        File.Copy(path, copy, overwrite: true);
        IReadOnlyList<string> versions = [];

        ForeignXml.Edit(copy, Password, xml =>
        {
            versions = [.. XDocument.Parse(xml).Descendants("Entry")
                .Single(entry => entry.Parent!.Name != "History" && Value(entry, "Title") == title)
                .Elements("History").Elements("Entry").Select(version => Value(version, "UserName")!)];
            return xml;
        });

        File.Delete(copy);
        return versions;
    }

    /// <summary>The item's versions as keypaste lists them, turned round to the order written.</summary>
    internal static IReadOnlyList<string> VersionsListed(Vault vault, EntryName? item = null) =>
        [.. vault.ReadHistory(item ?? Item)!.Select(version => version.Fields.Username).Reverse()];

    private static string? Value(XElement entry, string key) =>
        entry.Elements("String").FirstOrDefault(each => (string?)each.Element("Key") == key)?.Element("Value")?.Value;
}
