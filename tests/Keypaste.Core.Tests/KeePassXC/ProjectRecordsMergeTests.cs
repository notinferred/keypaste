using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// KeePassXC's merge of two copies keeps each copy's project records, and of a record both changed, the newer copy, which is why a
/// project's record is an entry rather than the database's custom data (S-0001a).
/// </summary>
[Trait("Level", "Process")]
public sealed class ProjectRecordsMergeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_copies_records_survive_KeePassXCs_merge_and_the_newer_copy_wins_for_one_both_changed(bool intoMine)
    {
        var clock = new ManualClock();
        using var file = new KeePassXcVault();
        using (var vault = file.Create(clock))
        {
            ProjectVariables.Set(vault, "shared", "BASE_KEY", "base-value");
            ProjectRecords.Ensure(vault, "shared");
            vault.Save();
        }

        var theirs = Path.Combine(file.Directory_, "theirs.kdbx");
        File.Copy(file.Path_, theirs);
        var mine = Change(file.Path_, clock, vault =>
        {
            ProjectVariables.Set(vault, "one", "ONE_KEY", "one-value");
            ProjectVariables.Set(vault, "shared", "mine", "MINE_KEY", "mine-value");
        });
        var them = Change(theirs, clock, vault =>
        {
            ProjectVariables.Set(vault, "two", "TWO_KEY", "two-value");
            ProjectVariables.Set(vault, "shared", "THEIR_KEY", "their-value");
        });

        // Their copy's entries an hour ahead of both copies' changes, so a merge takes their record of the shared project as the newer.
        var later = clock.GetUtcNow().UtcDateTime.AddHours(1);
        ForeignEdit.InFile(theirs, KeePassXcCli.Password, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                entry.LastModificationTime = later;
            }
        });

        var (target, source) = intoMine ? (file.Path_, theirs) : (theirs, file.Path_);
        var (exit, _, error) = KeePassXcCli.Try(KeePassXcCli.Password, ["merge", "-q", "-s", target, source]);
        Assert.True(exit == 0, $"keepassxc-cli merge exited {exit}: {error}");

        using var merged = ClaimedVault.Open(target, KeePassXcCli.Password);
        var records = ProjectRecords.Read(merged).ToDictionary(record => record.Name, StringComparer.Ordinal);
        Assert.Equal(["one", "shared", "two"], records.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(mine["one"].Id, records["one"].Id);
        Assert.Equal(them["two"].Id, records["two"].Id);
        Assert.Equal(them["shared"].Id, records["shared"].Id);

        // The newer copy's record won, and the variable only the older copy named comes back from its history with its ID.
        var mineKey = mine["shared"].Variables.Single(variable => variable.Field == "MINE_KEY");
        Assert.Equal([.. them["shared"].Variables, mineKey], records["shared"].Variables);
    }

    /// <summary>Makes the change, gives each touched project its IDs, saves, and answers each record as written.</summary>
    private static Dictionary<string, ProjectRecord> Change(string path, TimeProvider clock, Action<Vault> change)
    {
        using var vault = ClaimedVault.Open(path, KeePassXcCli.Password, clock);
        change(vault);

        foreach (var project in new[] { "one", "two", "shared" })
        {
            ProjectRecords.Ensure(vault, project);
        }

        vault.Save();
        return ProjectRecords.Read(vault).ToDictionary(record => record.Name, StringComparer.Ordinal);
    }
}
