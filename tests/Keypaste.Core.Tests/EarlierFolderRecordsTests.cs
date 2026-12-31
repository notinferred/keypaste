using KeePassLib;
using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault an earlier version sealed folder files with opens, saves and merges as any other: its project's seal key and its count of
/// allowed folders stay as they were, though nothing reads them any more.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EarlierFolderRecordsTests : IDisposable
{
    // Where 1.0.2 kept how many folders one computer had allowed.
    private static readonly EntryName _folders = new(ReservedGroups.Keys, "folders-5f1c");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-earlier-folders-").FullName;
    private readonly string _path;

    public EarlierFolderRecordsTests()
    {
        _path = UpgradeFixture.Copy(_directory);
        using var vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        vault.WriteRecord(_folders, AcafIds.Agent, "count", "2");
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Opening_upgrading_editing_and_saving_leave_the_records_as_they_were()
    {
        var before = Records(_path);
        Assert.Equal(["count", ProjectRecordText.SealKeyField, ProjectRecordText.SealKeyIdField], before.Select(record => record.Name));

        Edit(_path, vault =>
        {
            VaultUpgrade.Run(vault);
            ProjectVariables.Set(vault, "shop", "ADDED", "later");
        });

        Assert.Equal(before, Records(_path));
        using var saved = ClaimedVault.Open(_path, UpgradeFixture.Password);
        Assert.Empty(ProjectRecords.Findings(saved));
        Assert.Contains(EnvResolution.Resolve(saved, "shop", "dev", TimeProvider.System).Variables, variable => variable is { Key: "ADDED", Value: "later" });
    }

    [Fact]
    public void Two_copies_changed_apart_merge_and_keep_the_records()
    {
        var before = Records(_path);
        var theirs = Path.Combine(_directory, "theirs.kdbx");
        File.Copy(_path, theirs);
        Edit(theirs, vault => ProjectVariables.Set(vault, "shop", "THEIRS", "their-value"));

        Edit(_path, vault => ProjectVariables.Set(vault, "shop", "MINE", "my-value"));

        using (var open = ClaimedVault.Open(_path, UpgradeFixture.Password))
        {
            var merge = open.MergeConflictedCopy(theirs, save: true);
            Assert.True(merge.Outcome == VaultMergeSaveOutcome.Saved, merge.Reason);
        }

        Assert.Equal(before, Records(_path));
        using var merged = ClaimedVault.Open(_path, UpgradeFixture.Password);
        var dev = EnvResolution.Resolve(merged, "shop", "dev", TimeProvider.System).Variables.ToDictionary(variable => variable.Key, variable => variable.Value);
        Assert.Equal(("my-value", "their-value"), (dev["MINE"], dev["THEIRS"]));
    }

    private static void Edit(string path, Action<Vault> edit)
    {
        using var vault = ClaimedVault.Open(path, UpgradeFixture.Password);
        edit(vault);
        vault.Save();
    }

    /// <summary>The seal key, its ID and the count of folders in the file, read as another KeePass program would.</summary>
    private static List<(string Name, string Value)> Records(string path) => ForeignEdit.Read(path, UpgradeFixture.Password, database =>
        database.RootGroup.GetEntries(true)
            .SelectMany(entry => entry.Strings.Select(field => (Name: field.Key, Value: field.Value.ReadString(), Title: entry.Strings.ReadSafe(PwDefs.TitleField))))
            .Where(field => field.Name is ProjectRecordText.SealKeyField or ProjectRecordText.SealKeyIdField || (field.Name == "count" && field.Title == _folders.Title))
            .Select(field => (field.Name, field.Value))
            .Order()
            .ToList());
}
