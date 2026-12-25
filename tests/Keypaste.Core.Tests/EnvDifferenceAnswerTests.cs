using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What waits after an older copy changed an old <c>.env</c> item: listed without a value under the names its project and environments have
/// now, read one value at a time, and answered for a variable at once.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EnvDifferenceAnswerTests : IDisposable
{
    private const string _password = "pw";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-env-answer-").FullName;

    private string A => Path.Combine(_directory, "a.kdbx");

    private string B => Path.Combine(_directory, "b.kdbx");

    /// <summary>One vault of keypaste 1.0.2 on two computers, with FOO and BAR in shop, in dev and staging.</summary>
    public EnvDifferenceAnswerTests()
    {
        using (var vault = ClaimedVault.Create(A, _password, new ManualClock(Day(1))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(A, _password, database =>
        {
            database.RecycleBinEnabled = true;
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            AddHome(shop, "env:shop", ("FOO", "foo-1"), ("BAR", "bar-1"));
            AddHome(shop, "env:shop:staging", ("FOO", "foo-s"), ("BAR", "bar-s"));
        });
        File.Copy(A, B);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_listed_change_names_the_variable_and_dates_and_never_holds_a_value()
    {
        Waits("env:shop", ("FOO", "foo-5"));
        using var vault = Open(6);

        var difference = Assert.Single(vault.EnvDifferences());

        Assert.Equal(("shop", "FOO", Day(1), Day(5)), (difference.Project, difference.Key, difference.Changed!.Value, difference.EnvChanged));
        Assert.DoesNotContain(
            typeof(EnvDifference).GetProperties().Select(property => property.GetValue(difference)?.ToString() ?? string.Empty),
            text => text.Contains("foo-", StringComparison.Ordinal));
        Assert.Equal("foo-5", vault.ReadEnvDifferenceValue(difference));
        Assert.Equal("foo-1", vault.ReadField(difference.Item!, difference.Field!));
    }

    [Fact]
    public void A_removal_has_no_value_to_read_and_an_answered_change_has_none_either()
    {
        Waits("env:shop", ("FOO", null), ("BAR", "bar-5"));
        using var vault = Open(6);
        var differences = vault.EnvDifferences();

        Assert.Equal(["BAR Changed bar-5", "FOO Removed "], differences.Select(each => $"{each.Key} {each.Kind} {vault.ReadEnvDifferenceValue(each)}"));
        Assert.True(vault.LeaveEnvDifference(differences[0]));
        Assert.Null(vault.ReadEnvDifferenceValue(differences[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_waits_follows_its_project_to_its_new_name(bool renamedBeforeItArrives)
    {
        if (renamedBeforeItArrives)
        {
            Upgrade();
            InKeypaste(3, vault => Rename(vault, "shop", "store"));
            OldCopyArrives("env:shop", ("FOO", "foo-5"));
        }
        else
        {
            Waits("env:shop", ("FOO", "foo-5"));
            InKeypaste(6, vault => Rename(vault, "shop", "store"));
        }

        InKeypaste(7, vault =>
        {
            Assert.Equal(["store/dev FOO Changed"], Listed(vault));
            Assert.True(vault.TakeEnvDifference(Assert.Single(vault.EnvDifferences())));
        });

        using var reopened = Open(8);
        Assert.Equal("BAR=bar-1 FOO=foo-5", Values(reopened, "store", "dev"));
        Assert.Equal(["store"], Projects(reopened));
    }

    [Fact]
    public void What_waits_follows_its_environment_to_its_new_name()
    {
        Waits("env:shop:staging", ("FOO", "foo-5"));
        InKeypaste(6, vault =>
        {
            var rename = StageRename.Preview(vault, "shop", "staging", "preview");
            Assert.True(rename.TryApply(vault, out var problem), problem);
        });
        using var reopened = Open(7);

        Assert.Equal(["shop/preview FOO Changed"], Listed(reopened));
    }

    /// <summary>The variable's own item is in the Trash, so only the links say which of the two projects had it.</summary>
    [Fact]
    public void A_variable_of_a_renamed_project_never_goes_to_a_new_project_of_the_old_name()
    {
        Waits("env:shop", ("FOO", "foo-5"));
        InKeypaste(6, vault =>
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO") { Uuid = Assert.Single(vault.EnvDifferences()).Item!.Uuid }, out _));
            Rename(vault, "shop", "store");
            ProjectVariables.Set(vault, "shop", "OTHER", "other-1");
        });
        InKeypaste(7, vault =>
        {
            Assert.Equal(["store/dev FOO Added"], Listed(vault));
            Assert.True(vault.TakeEnvDifference(Assert.Single(vault.EnvDifferences())));
        });

        using var reopened = Open(8);
        Assert.Equal("BAR=bar-1 FOO=foo-5", Values(reopened, "store", "dev"));
        Assert.Equal("OTHER=other-1", Values(reopened, "shop", "dev"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_change_in_a_deleted_project_waits_under_its_name_and_only_a_yes_brings_it_back(bool take)
    {
        Waits("env:shop", ("FOO", "foo-5"));
        InKeypaste(6, vault =>
        {
            var deletion = ProjectDeletion.Preview(vault, "shop");
            Assert.True(deletion.TryApply(vault, out var problem), problem);
        });
        InKeypaste(7, vault =>
        {
            Assert.Empty(Projects(vault));
            Assert.Equal(["shop/dev FOO Added"], Listed(vault));
            var difference = Assert.Single(vault.EnvDifferences());
            Assert.True(take ? vault.TakeEnvDifference(difference) : vault.LeaveEnvDifference(difference));
        });

        using var reopened = Open(8);
        Assert.Equal(take ? ["shop"] : [], Projects(reopened));
        Assert.Equal(take ? "FOO=foo-5" : string.Empty, Values(reopened, "shop", "dev"));
        Assert.Empty(reopened.EnvDifferences());

        if (take)
        {
            var memberships = ProjectMemberships.Read(reopened);
            var uuid = Assert.Single(reopened.ReadEntries()).Uuid!;
            Assert.Equal(StageMembership.Member, memberships.Of(uuid, Assert.Single(memberships.IdsOf("shop"))));
        }
    }

    [Theory]
    [InlineData("foo-6", "foo-6")]
    [InlineData("foo-5", "foo-5")]
    [InlineData(null, "foo-1")]
    public void One_answer_settles_every_other_value_of_a_variable(string? taken, string inUse)
    {
        Waits("env:shop", ("FOO", "foo-5"), ("BAR", "bar-5"));
        OldEdit("env:shop", 6, ("FOO", "foo-6"));
        MergeOldCopy(7);

        InKeypaste(8, vault =>
        {
            var ofFoo = vault.EnvDifferences().Where(difference => difference.Key == "FOO").ToList();
            Assert.Equal(["foo-5", "foo-6"], ofFoo.Select(vault.ReadEnvDifferenceValue));
            Assert.True(vault.AnswerEnvDifferences(ofFoo, ofFoo.Find(difference => vault.ReadEnvDifferenceValue(difference) == taken)));
            Assert.False(vault.AnswerEnvDifferences(ofFoo, taken: null));
        });
        MergeOldCopy(9);

        using var reopened = Open(10);
        Assert.Equal($"BAR=bar-1 FOO={inUse}", Values(reopened, "shop", "dev"));
        Assert.Equal(["shop/dev BAR Changed"], Listed(reopened));
    }

    /// <summary>One of the values was answered since they were listed, so the person looks again and nothing else changes.</summary>
    [Fact]
    public void An_answer_that_covers_a_value_answered_since_changes_nothing()
    {
        Waits("env:shop", ("FOO", "foo-5"));
        OldEdit("env:shop", 6, ("FOO", "foo-6"));
        MergeOldCopy(7);
        using var vault = Open(8);
        var listed = vault.EnvDifferences();
        Assert.True(vault.LeaveEnvDifference(listed[0]));

        Assert.False(vault.AnswerEnvDifferences(listed, listed[1]));

        Assert.Equal("BAR=bar-1 FOO=foo-1", Values(vault, "shop", "dev"));
        Assert.Equal("foo-6", vault.ReadEnvDifferenceValue(Assert.Single(vault.EnvDifferences())));
    }

    [Fact]
    public void The_persons_choices_are_written_together_or_not_at_all()
    {
        Waits("env:shop", ("FOO", "foo-5"), ("BAR", null));
        using var vault = Open(6);
        var keys = OtherValues.Read(vault);
        Assert.Equal([("BAR", true), ("FOO", false)], keys.Select(key => (key.Key, Assert.Single(key.Others).IsRemoval)));
        Assert.Equal(("foo-1", "foo-5"), (OtherValues.ReadInUse(vault, keys[1]), OtherValues.ReadOther(vault, keys[1], keys[1].Others[0])));
        Assert.Null(OtherValues.ReadOther(vault, keys[0], keys[0].Others[0]));

        Assert.True(OtherValues.Choose(vault, [(keys[0], null)]));
        Assert.False(OtherValues.Choose(vault, [(keys[1], keys[1].Others[0]), (keys[0], null)]));
        Assert.Equal(["FOO"], OtherValues.Read(vault).Select(key => key.Key));
        Assert.Equal("BAR=bar-1 FOO=foo-1", Values(vault, "shop", "dev"));

        Assert.True(OtherValues.Choose(vault, [(keys[1], keys[1].Others[0])]));
        Assert.Empty(OtherValues.Read(vault));
        Assert.Equal("BAR=bar-1 FOO=foo-5", Values(vault, "shop", "dev"));
    }

    private static DateTimeOffset Day(int day) => new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private Vault Open(int day) => ClaimedVault.Open(A, _password, new ManualClock(Day(day)));

    private void InKeypaste(int day, Action<Vault> work)
    {
        using var vault = Open(day);
        work(vault);
        vault.Save();
    }

    private void Upgrade()
    {
        using var vault = Open(2);
        VaultUpgrade.Run(vault);
    }

    /// <summary>The vault is upgraded, and then the older copy's change on day 5 reaches it.</summary>
    private void Waits(string tag, params (string Name, string? Value)[] changes)
    {
        Upgrade();
        OldCopyArrives(tag, changes);
    }

    private void OldCopyArrives(string tag, params (string Name, string? Value)[] changes)
    {
        OldEdit(tag, 5, changes);
        MergeOldCopy(5);
    }

    private void MergeOldCopy(int day)
    {
        var copy = Path.Combine(_directory, "arrives.kdbx");
        File.Copy(B, copy, overwrite: true);
        using var vault = Open(day);
        var merged = vault.MergeConflictedCopy(copy, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
    }

    private void OldEdit(string tag, int day, params (string Name, string? Value)[] changes) =>
        ForeignEdit.InFile(B, _password, database =>
        {
            var home = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env" && entry.HasTag(tag));
            home.CreateBackup(database);

            foreach (var (name, value) in changes)
            {
                if (value is null)
                {
                    home.Strings.Remove(name);
                }
                else
                {
                    home.Strings.Set(name, new ProtectedString(true, value));
                }
            }

            home.LastModificationTime = Day(day).UtcDateTime;
        });

    private static void AddHome(PwGroup shop, string tag, params (string Name, string Value)[] variables)
    {
        var at = Day(1).UtcDateTime;
        var home = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LastAccessTime = at, LocationChanged = at, ExpiryTime = at };
        home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
        home.AddTag(tag);

        foreach (var (name, value) in variables)
        {
            home.Strings.Set(name, new ProtectedString(true, value));
        }

        shop.AddEntry(home, true);
    }

    private static void Rename(Vault vault, string project, string renamed)
    {
        var rename = ProjectRename.Preview(vault, project, renamed);
        Assert.True(rename.TryApply(vault, out var problem), problem);
    }

    private static List<string> Listed(Vault vault) => [.. vault.EnvDifferences().Select(difference => difference.ToString())];

    private static List<string> Projects(Vault vault) => [.. ProjectCatalog.Read(vault).Projects.Select(project => project.Name)];

    private static string Values(Vault vault, string project, string environment) =>
        string.Join(' ', EnvResolution.List(vault, project, environment).Variables.Select(variable => $"{variable.Key}={variable.Value}").Order(StringComparer.Ordinal));
}
