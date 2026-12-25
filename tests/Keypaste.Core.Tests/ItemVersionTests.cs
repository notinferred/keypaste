using System.Text;
using KeePassLib;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What was changed to make each version of an item, by name, never by value and never by whom.</summary>
[Trait("Level", "Integration")]
public sealed class ItemVersionTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _secret = "SENTINEL-old-value";
    private static readonly EntryName _item = new(string.Empty, "newsletter");
    private static readonly DateTime _written = new(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-versions-").FullName;

    private string File => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Each_version_names_what_changed_in_it_newest_first_and_the_oldest_is_the_creation()
    {
        using (var vault = ClaimedVault.Create(File, _master, new ManualClock(_written)))
        {
            vault.AddEntry(new VaultEntry { Title = "newsletter", Username = "sam", Password = _secret });
            Assert.True(vault.SetFields(_item, [new FieldWrite("API_KEY", _secret), new FieldWrite("Region", "eu", Protect: false)]));
            Assert.True(vault.SetFields(_item, [new FieldWrite("API_KEY", _secret + "2")]));
            Assert.True(vault.SetFields(_item, [new FieldWrite("Region", "us", Protect: false)]));
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("API_KEY", "STRIPE_KEY")] }).Outcome);
            Assert.True(vault.RemoveField(_item, "Region"));
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Password = "another", Notes = "Rotated." }).Outcome);
            Assert.True(vault.AddTag(_item, "work"));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(File, _master);
        var versions = reopened.ReadVersions(_item)!;

        Assert.Equal(
            [
                "tags", "Changed Password, Added Notes", "Removed Region", "Renamed API_KEY>STRIPE_KEY", "Changed Region", "Changed API_KEY", "Added API_KEY, Added Region", "created",
            ],
            versions.Select(Said));
        Assert.Equal(reopened.ReadHistory(_item)!.Select(revision => revision.ModifiedUtc), versions.Skip(1).Select(version => version.ModifiedUtc));
        Assert.DoesNotContain(versions, version => version.ToString().Contains("SENTINEL", StringComparison.Ordinal) || version.Changes.Any(change => change.ToString().Contains("SENTINEL", StringComparison.Ordinal)));
    }

    /// <summary>Two gone fields of one value, or an empty one, leave it unknown whether one was renamed, so it says removed and added; a plain field that became protected with the same value is no change of value.</summary>
    [Fact]
    public void A_rename_is_said_only_when_one_field_can_have_been_renamed()
    {
        WriteElsewhere(entry =>
        {
            entry.Strings.Set("ONE", new ProtectedString(true, _secret));
            entry.Strings.Set("TWO", new ProtectedString(true, _secret));
            entry.Strings.Set("Host", new ProtectedString(false, "db.acme.dev"));
            entry.Strings.Set("EMPTY", new ProtectedString(true, string.Empty));
        },
        entry =>
        {
            entry.Strings.Remove("ONE");
            entry.Strings.Remove("TWO");
            entry.Strings.Set("THREE", new ProtectedString(true, _secret));
            entry.Strings.Set("Host", new ProtectedString(true, "db.acme.dev"));
            entry.Strings.Remove("EMPTY");
            entry.Strings.Set("VACANT", new ProtectedString(true, string.Empty));
        });

        using var vault = ClaimedVault.Open(File, _master);

        Assert.Equal(["Added THREE, Added VACANT, Removed EMPTY, Removed ONE, Removed TWO", "created"], vault.ReadVersions(_item)!.Select(Said));
    }

    [Fact]
    public void One_gone_field_whose_value_two_new_ones_hold_is_not_said_to_be_renamed()
    {
        WriteElsewhere(entry => entry.Strings.Set("ONE", new ProtectedString(true, _secret)), entry =>
        {
            entry.Strings.Remove("ONE");
            entry.Strings.Set("TWO", new ProtectedString(true, _secret));
            entry.Strings.Set("THREE", new ProtectedString(true, _secret));
        });

        using var vault = ClaimedVault.Open(File, _master);

        Assert.Equal("Added THREE, Added TWO, Removed ONE", Said(vault.ReadVersions(_item)![0]));
    }

    [Fact]
    public void Another_programs_version_names_its_attachments_and_line_ends_alone_are_no_change()
    {
        WriteElsewhere(entry =>
        {
            entry.Strings.Set("Script", new ProtectedString(true, "one\r\ntwo"));
            entry.Binaries.Set("kept.pem", new ProtectedBinary(false, [1, 2]));
            entry.Binaries.Set("gone.pem", new ProtectedBinary(false, [1]));
        },
        entry =>
        {
            entry.Strings.Set("Script", new ProtectedString(true, "one\ntwo"));
            entry.Binaries.Set("kept.pem", new ProtectedBinary(true, [3, 4]));
            entry.Binaries.Remove("gone.pem");
            entry.Binaries.Set("URL", new ProtectedBinary(false, [1]));
        });

        using var vault = ClaimedVault.Open(File, _master);
        var version = vault.ReadVersions(_item)![0];

        Assert.Equal("Added URL, Changed kept.pem, Removed gone.pem", string.Join(", ", version.Changes.Select(change => $"{change.Kind} {change.Name}").Order(StringComparer.Ordinal)));
        Assert.All(version.Changes, change => Assert.True(change.IsAttachment));
    }

    /// <summary>A save that changed nothing says so, apart from one that changed what isn't a field, such as the icon.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_version_that_differs_in_no_field_says_whether_anything_else_does(bool changesIcon)
    {
        WriteElsewhere(entry => entry.CustomData.Set("_LAST_MODIFIED", "one"), entry =>
        {
            entry.CustomData.Set("_LAST_MODIFIED", "two");
            entry.IconId = changesIcon ? PwIcon.Star : entry.IconId;
        });

        using var vault = ClaimedVault.Open(File, _master);
        var version = vault.ReadVersions(_item)![0];

        Assert.Empty(version.Changes);
        Assert.False(version.TagsChanged);
        Assert.Equal(changesIcon, version.OtherDetailsChanged);
    }

    /// <summary>Edits made in one go are a second apart, so the oldest one the history's limit leaves isn't taken for the item's creation.</summary>
    [Fact]
    public void The_oldest_of_edits_made_in_one_go_is_not_called_the_creation()
    {
        using var vault = ClaimedVault.Create(File, _master, new ManualClock(_written));
        vault.AddEntry(new VaultEntry { Title = "newsletter" });

        for (var edit = 1; edit <= 11; edit++)
        {
            Assert.True(vault.SetFields(_item, [new FieldWrite("COUNT", $"{edit}", Protect: false)]));
        }

        var versions = vault.ReadVersions(_item)!;

        Assert.Equal(11, versions.Count);
        Assert.True(versions[^1].IsOldest);
        Assert.DoesNotContain(versions, version => version.IsCreation);
    }

    /// <summary>The first versions were trimmed, so the oldest one left isn't what the item was made as and says no more than that.</summary>
    [Fact]
    public void An_oldest_version_made_after_the_item_was_created_is_not_called_the_creation()
    {
        WriteElsewhere(entry => entry.CreationTime = _written.AddDays(-30), entry => entry.Strings.Set("ONE", new ProtectedString(true, _secret)));

        using var vault = ClaimedVault.Open(File, _master);
        var oldest = vault.ReadVersions(_item)![^1];

        Assert.True(oldest.IsOldest);
        Assert.False(oldest.IsCreation);
        Assert.Empty(oldest.Changes);
    }

    /// <summary>A version a merge kept from another copy was made from none of those beside it, so nothing is said of it and the next compares with the one before it.</summary>
    [Fact]
    public void A_version_a_merge_kept_is_left_out_of_the_comparison()
    {
        WriteElsewhere(entry => entry.Strings.Set("ONE", new ProtectedString(true, "a")), entry =>
        {
            var kept = entry.History.GetAt(0).CloneDeep();
            kept.Strings.Set("THEIRS", new ProtectedString(true, _secret));
            kept.CustomData.Set(PwEntry.KeptVersionKey, "1");
            kept.LastModificationTime = _written.AddMinutes(1);
            entry.History.Add(kept);
            entry.Strings.Set("ONE", new ProtectedString(true, "b"));
        });

        using var vault = ClaimedVault.Open(File, _master);
        var versions = vault.ReadVersions(_item)!;

        Assert.Equal(["Changed ONE", string.Empty, "created"], versions.Select(Said));
        Assert.True(versions[1].IsFromMerge);
    }

    [Fact]
    public void An_item_that_is_not_there_has_no_versions_and_one_never_changed_has_its_own()
    {
        using var vault = ClaimedVault.Create(File, _master);
        vault.AddEntry(new VaultEntry { Title = "newsletter" });

        Assert.Null(vault.ReadVersions(new EntryName(string.Empty, "missing")));
        Assert.True(Assert.Single(vault.ReadVersions(_item)!).IsCreation);
    }

    private static string Said(ItemVersion version) => version.IsCreation ? "created" : string.Join(", ", version.Changes
        .Select(change => $"{change.Kind} {(change.From is { } from ? from + ">" : string.Empty)}{change.Name}")
        .Concat(version.TagsChanged ? ["tags"] : []));

    /// <summary>A vault another KeePass program wrote, whose item has two versions.</summary>
    private void WriteElsewhere(Action<PwEntry> first, Action<PwEntry> second)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new();

        try
        {
            database.New(IOConnectionInfo.FromPath(File), key);
            var kdf = new AesKdf();
            var parameters = kdf.GetDefaultParameters();
            parameters.SetUInt64(AesKdf.ParamRounds, 1000);
            database.KdfParameters = parameters;

            PwEntry entry = new(true, true) { CreationTime = _written, LastModificationTime = _written };
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, _item.Title));
            first(entry);
            database.RootGroup.AddEntry(entry, true);
            entry.CreateBackup(database);
            second(entry);
            entry.LastModificationTime = _written.AddHours(1);
            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }
}
