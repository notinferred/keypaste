using Keypaste.Core.Audit;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A line names a project, a stage and an item by its ID, and is shown by what each is called now.</summary>
[Trait("Level", "Integration")]
public sealed class AuditNamesTests : IDisposable
{
    private const string _key = "0123456789abcdef";
    private static readonly EntryName _login = new("Work/AWS", "console");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-audit-names-").FullName;
    private readonly Vault _vault;

    public AuditNamesTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        ProjectVariables.Set(_vault, "shop", "prod", "API_KEY", "prod-key");
        _vault.AddEntry(new VaultEntry { GroupPath = _login.GroupPath, Title = _login.Title, Password = "login" });
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("env/shop/prod", "env/store/live")]
    [InlineData("shop/prod", "store/live")]
    public void ARenamedProjectAndStage_AreShownByTheirNamesNow(string written, string now)
    {
        var line = About(written, "shop", "prod");
        Rename("shop", "store");
        Assert.True(StageRename.Preview(_vault, "store", "prod", "live").TryApply(_vault, out var problem), problem);

        Assert.Equal(now, Names(line).Now(line).Entry);
    }

    [Fact]
    public void ANameUsedAgain_IsNotShownAsTheProjectThatHadIt()
    {
        var line = About("env/shop/prod", "shop", "prod");
        Rename("shop", "store");
        ProjectVariables.Set(_vault, "shop", "prod", "OTHER", "x");
        var later = About("env/shop/prod", "shop", "prod");

        var names = Names(line, later);
        Assert.Equal("env/store/prod", names.Now(line).Entry);
        Assert.Equal("env/shop/prod", names.Now(later).Entry);
    }

    [Fact]
    public void ARenamedItem_IsShownByItsNameNow()
    {
        var line = Line() with { Entry = EntryName.Shown(_login), Item = Item(_login), Entries = [EntryName.Shown(_login)], Items = [Item(_login)] };
        Assert.Equal(OrganizeOutcome.Renamed, _vault.RenameEntry(_login, "root", out _));

        var now = Names(line).Now(line);
        Assert.Equal("Work/AWS/root", now.Entry);
        Assert.Equal(["Work/AWS/root"], now.Entries);
        Assert.Equal("Work/AWS/console", Names(line).Now(line with { Vault = "fedcba9876543210" }).Entry);
    }

    [Fact]
    public void Only_the_vault_that_answered_supplies_todays_name_even_when_a_copy_holds_the_same_item()
    {
        var moved = Line() with { Vault = "old", VaultId = "kept", Entry = EntryName.Shown(_login), Item = Item(_login) };
        var copy = moved with { Vault = _key, VaultId = "copy" };
        var before = moved with { VaultId = null };
        var names = AuditNames.Read([moved, copy, before], _key, _ => "Work/AWS/root", _ => null, "kept");

        Assert.Equal("Work/AWS/root", names.Now(moved).Entry);
        Assert.Equal(copy.Entry, names.Now(copy).Entry);
        Assert.Equal(before.Entry, names.Now(before).Entry);
        Assert.Equal("Work/AWS/root", names.Now(before with { Vault = _key }).Entry);
        var removed = AuditNames.Read([moved, copy], _key, _ => null, _ => null, "kept");
        Assert.True(removed.IsGone(moved));
        Assert.False(removed.IsGone(copy));
    }

    [Fact]
    public void ADeletedItem_KeepsTheNameItWasWrittenWith_AndIsGone()
    {
        var line = Line() with { Entry = EntryName.Shown(_login), Item = Item(_login) };
        Assert.False(Names(line).IsGone(line));
        _vault.RemoveEntry(_login);
        _vault.AddEntry(new VaultEntry { GroupPath = _login.GroupPath, Title = _login.Title, Password = "another" });

        Assert.Equal("Work/AWS/console", Names(line).Now(line).Entry);
        Assert.True(Names(line).IsGone(line));
        Assert.False(AuditNames.None.IsGone(line));
    }

    [Fact]
    public void ALineWrittenBeforeIds_KeepsItsNames()
    {
        var line = Line() with { Entry = "env/shop/prod" };
        Rename("shop", "store");

        Assert.Equal("env/shop/prod", Names(line).Now(line).Entry);
    }

    private static AuditEntry Line() => new() { Line = 1, Vault = _key, Tool = AuditTools.Run };

    private AuditEntry About(string written, string project, string stage)
    {
        var place = new AuditPlace(project, stage).IdentifiedIn(_vault);
        Assert.NotNull(place.ProjectId);
        Assert.NotNull(place.StageId);
        return Line() with { Entry = written, Place = new AuditPlace(string.Empty, null) { ProjectId = place.ProjectId, StageId = place.StageId } };
    }

    private AuditNames Names(params AuditEntry[] lines) =>
        AuditNames.Read(lines, _key, item => _vault.EntryNameOf(item) is { } name ? EntryName.Shown(name) : null, place => place.NamedIn(_vault));

    private string Item(EntryName name) => _vault.EntryUuid(name)!;

    private void Rename(string from, string to) => Assert.True(ProjectRename.Preview(_vault, from, to).TryApply(_vault, out var problem), problem);
}
