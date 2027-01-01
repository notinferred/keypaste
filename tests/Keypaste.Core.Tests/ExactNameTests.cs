using System.Text;
using KeePassLib;
using KeePassLib.Security;
using Xunit;
using static Keypaste.Core.Tests.TestCulture;

namespace Keypaste.Core.Tests;

/// <summary>
/// Two names in a file that differ in any character are two names under every culture, as they are to KeePassXC and the command line, though a
/// culture compares some as equal: each keeps its own value when read, saved and merged, and the order of names a person sees stays as it was.
/// </summary>
/// <remarks>Cultures differ only with ICU, so without it only the invariant cases run.</remarks>
[Trait("Level", "Integration")]
public sealed class ExactNameTests : IDisposable
{
    private const string _password = "correct horse battery staple";
    private const string _plain = "FOO";
    private const string _invisible = "FO\u200BO";
    private const string _composed = "caf\u00E9";
    private const string _decomposed = "cafe\u0301";

    private static readonly string[] _names = [_plain, _invisible, _composed, _decomposed];

    private static readonly EntryName _item = new("work", "stripe");

    private static readonly EntryName _other = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-exact-names-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string CopyPath => Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");

    public static TheoryData<string> Cultures => [string.Empty, "en-US", "de-DE", "tr-TR", "ar-SA", "ja-JP"];

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [MemberData(nameof(Cultures))]
    public void Every_name_keeps_its_own_value_through_a_read_and_a_save(string culture)
    {
        SkipWithoutIcu(culture);
        Seed();

        Under(culture, () =>
        {
            using var vault = ClaimedVault.Open(VaultPath, _password);
            Assert.Equal(_names.Select(ValueOf), _names.Select(name => vault.ReadField(_item, name)));
            Assert.Equal(_names.Order(StringComparer.Ordinal), vault.Fields(_item)!.Select(field => field.Name));
            Assert.Equal(_names.Select(ValueOf), _names.Select(name => vault.ReadRevisionField(_item, 0, name)));
            Assert.Equal(_names.Order(StringComparer.Ordinal), vault.Attachments(_item)!.Select(attachment => attachment.Name));
            Assert.True(vault.SetFields(_other, [new FieldWrite("TOKEN", "changed")]));
            vault.Save();
            return true;
        });

        AssertHeld(VaultPath);
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void Every_name_keeps_its_own_value_through_a_merge_that_joins_both_copies_changes(string culture)
    {
        SkipWithoutIcu(culture);
        Seed();
        File.Copy(VaultPath, CopyPath);
        ForeignEdit.Apply(VaultPath, _password, _item.Title, DateTime.UtcNow.AddMinutes(1), entry => entry.Strings.Set(_plain, new ProtectedString(true, "changed here")));
        ForeignEdit.Apply(CopyPath, _password, _item.Title, DateTime.UtcNow.AddMinutes(2), entry => entry.Strings.Set(_invisible, new ProtectedString(true, "changed there")));

        var merged = Under(culture, () =>
        {
            using var vault = ClaimedVault.Open(VaultPath, _password);
            return vault.MergeConflictedCopy(CopyPath, save: true).Outcome;
        });

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged);
        Assert.Equal(
            ["changed here", "changed there", ValueOf(_composed), ValueOf(_decomposed)],
            ForeignEdit.Read(VaultPath, _password, database => _names.Select(name => Entry(database).Strings.ReadSafe(name)).ToList()));
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void A_copy_saved_under_another_culture_holds_no_change_and_each_open_shows_one_order(string culture)
    {
        SkipWithoutIcu(culture);
        string[] mixed = ["zeta", "_KEY", "apple", "Banana", "I", "i", "\u0130", "\u0131", "a-b", "ab", "\u3042", "\u30A2", "\u0627", "Z9", "Z10", "stra\u00DFe", "strasse"];
        Seed(mixed);
        File.Copy(VaultPath, CopyPath);

        Under(culture, () =>
        {
            using (var vault = ClaimedVault.Open(CopyPath, _password))
            {
                Assert.True(vault.SetFields(_other, [new FieldWrite("TOKEN", "changed")]));
                vault.Save();
            }

            using var open = ClaimedVault.Open(VaultPath, _password);
            var shown = open.Fields(_item)!.Select(field => field.Name).ToList();
            Assert.Equal(mixed.Order(StringComparer.Ordinal), shown);

            var merge = open.MergeConflictedCopy(CopyPath, save: false);
            Assert.Empty(merge.Report!.Conflicts);
            Assert.Empty(merge.Report.Combined);
            Assert.Equal([_other.Title], merge.Report.Taken.Select(taken => taken.Title));

            File.Copy(CopyPath, VaultPath, overwrite: true);
            using var again = ClaimedVault.Open(VaultPath, _password);
            Assert.Equal(shown, again.Fields(_item)!.Select(field => field.Name));
            Assert.Equal(open.ReadHistory(_item)!.Count, again.ReadHistory(_item)!.Count);
            Assert.Equal(open.ReadTimes(_item)!.Modified, again.ReadTimes(_item)!.Modified);
            Assert.False(again.HasFileChangedSinceOpen());
            return true;
        });
    }

    [Fact]
    public void Attachments_named_in_a_version_and_by_a_search_keep_the_persons_own_order()
    {
        SkipWithoutIcu("en-US");
        Seed(["alpha.txt", "Beta.txt", "gamma.txt"]);

        Under("en-US", () =>
        {
            using var vault = ClaimedVault.Open(VaultPath, _password);
            Assert.Equal(["alpha.txt", "Beta.txt", "gamma.txt"], vault.ReadVersions(_item)!.SelectMany(version => version.Changes).Where(change => change.IsAttachment).Select(change => change.Name));
            Assert.Equal(["alpha.txt", "Beta.txt", "gamma.txt"], Assert.Single(vault.SearchShown("txt")).Marks.Where(mark => mark.Field == MatchedFields.Attachment).Select(mark => mark.Label));
            return true;
        });
    }

    private static void SkipWithoutIcu(string culture) => Assert.SkipUnless(culture.Length == 0 || HasIcu, "needs ICU");

    private static string ValueOf(string name) => "value of " + string.Join(' ', name.Select(character => ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));

    private void Seed(IReadOnlyList<string>? names = null) => Under(string.Empty, () =>
    {
        using (var vault = ClaimedVault.Create(VaultPath, _password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Password = "one" });
            vault.AddEntry(new VaultEntry { GroupPath = _other.GroupPath, Title = _other.Title, Password = "two" });
            vault.Save();
        }

        ForeignEdit.InFile(VaultPath, _password, database =>
        {
            var entry = Entry(database);
            entry.LastModificationTime = DateTime.UtcNow.AddHours(-2);
            entry.CreateBackup(database);
            entry.LastModificationTime = DateTime.UtcNow.AddHours(-1);

            foreach (var name in names ?? _names)
            {
                entry.Strings.Set(name, new ProtectedString(true, ValueOf(name)));
                entry.Binaries.Set(name, new ProtectedBinary(true, Encoding.UTF8.GetBytes(ValueOf(name))));
                entry.CustomData.Set(name, ValueOf(name));
                entry.ParentGroup.CustomData.Set(name, ValueOf(name));
                database.CustomData.Set(name, ValueOf(name));
            }

            entry.CreateBackup(database);
        });
        return true;
    });

    private static PwEntry Entry(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _item.Title);

    private static void AssertHeld(string path) => Under(string.Empty, () => ForeignEdit.Read(path, _password, database =>
    {
        var entry = Entry(database);

        foreach (var name in _names)
        {
            foreach (var version in (PwEntry[])[entry, entry.History.Last()])
            {
                Assert.Equal(ValueOf(name), version.Strings.ReadSafe(name));
                Assert.Equal(ValueOf(name), Encoding.UTF8.GetString(version.Binaries.Get(name).ReadData()));
                Assert.Equal(ValueOf(name), version.CustomData.Get(name));
            }

            Assert.Equal(ValueOf(name), entry.ParentGroup.CustomData.Get(name));
            Assert.Equal(ValueOf(name), database.CustomData.Get(name));
        }

        return true;
    }));
}
