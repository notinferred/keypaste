using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// The installed KeePassXC's own merge of two copies: the newer copy of an item brings its links, the older copy's stay in its history,
/// and keypaste opens the result with every member, refusal and question it should have.
/// </summary>
[Trait("Level", "Process")]
public sealed class ProjectIdentityMergeTests
{
    private static readonly EntryName _login = new("logins", "database");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_keeps_members_through_a_rename_and_asks_for_none_it_should_not(bool intoMine)
    {
        ManualClock clock = new();
        using KeePassXcVault file = new();
        string shop;

        using (var vault = file.Create(clock))
        {
            Add(vault, "database", "env:shop:prod");
            Add(vault, "mail", "env:shop:prod");
            vault.Save();
            shop = Assert.Single(ProjectMemberships.Read(vault).IdsOf("shop"));
        }

        var theirs = Path.Combine(file.Directory_, "theirs.kdbx");
        File.Copy(file.Path_, theirs);
        Change(file.Path_, clock, vault => Assert.True(ProjectRename.Preview(vault, "shop", "store").TryApply(vault, out var problem), problem));
        Change(theirs, clock, vault =>
        {
            Add(vault, "beta", "env:shop:beta");
            ProjectRecords.Ensure(vault, "shop");
        });

        using var merged = Merged(file.Path_, theirs, intoMine, clock);
        var memberships = ProjectMemberships.Read(merged);
        Assert.Equal([shop], memberships.IdsOf("store"));

        foreach (var title in new[] { "database", "mail", "beta" })
        {
            Assert.Equal(StageMembership.Member, memberships.Of(merged.EntryUuid(new EntryName("logins", title))!, shop));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_of_two_moves_follows_the_later_and_never_opens_the_other(bool intoMine)
    {
        ManualClock clock = new();
        using KeePassXcVault file = new();

        using (var vault = file.Create(clock))
        {
            Add(vault, "database", "env:shop:prod");
            Add(vault, "ledger", "env:bank");
            Add(vault, "mail", "env:post");
            vault.Save();
        }

        var theirs = Path.Combine(file.Directory_, "theirs.kdbx");
        File.Copy(file.Path_, theirs);
        Change(file.Path_, clock, vault => Move(vault, "env:bank"));
        Change(theirs, clock, vault =>
        {
            Move(vault, "env:post");
            vault.SetFields(_login, [new FieldWrite("DATABASE_URL", "their-value", Protect: true)]);
        });

        using var merged = Merged(file.Path_, theirs, intoMine, clock);
        var memberships = ProjectMemberships.Read(merged);
        var item = merged.EntryUuid(_login)!;
        Assert.Equal("their-value", merged.ReadField(_login, "DATABASE_URL"));
        Assert.NotEqual(StageMembership.NotIn, memberships.Of(item, Assert.Single(memberships.IdsOf("post"))));
        Assert.NotEqual(StageMembership.Member, memberships.Of(item, Assert.Single(memberships.IdsOf("bank"))));
        Assert.NotEqual(StageMembership.Member, memberships.Of(item, Assert.Single(memberships.IdsOf("shop"))));
    }

    private static Vault Merged(string mine, string theirs, bool intoMine, TimeProvider clock)
    {
        var (target, source) = intoMine ? (mine, theirs) : (theirs, mine);
        var (exit, _, error) = KeePassXcCli.Try(KeePassXcCli.Password, ["merge", "-q", "-s", target, source]);
        Assert.True(exit == 0, $"keepassxc-cli merge exited {exit}: {error}");
        return ClaimedVault.Open(target, KeePassXcCli.Password, clock);
    }

    private static void Move(Vault vault, string tag)
    {
        vault.RemoveTags(_login, ["env:shop:prod"]);
        vault.AddTag(_login, tag);
    }

    private static void Change(string path, ManualClock clock, Action<Vault> change)
    {
        clock.Advance(TimeSpan.FromHours(1));
        using var vault = ClaimedVault.Open(path, KeePassXcCli.Password, clock);
        change(vault);
        vault.Save();
    }

    private static void Add(Vault vault, string title, string tag)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = title, Password = "merge-sentinel" });
        vault.AddTag(new EntryName("logins", title), tag);
    }
}
