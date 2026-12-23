using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which items are a project's own variables, read from what the vault already holds: the item's folder, its tags and its title.</summary>
[Trait("Level", "Integration")]
public sealed class VariableItemTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private static readonly EntryName _token = new("env/billing", "TOKEN");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-variable-items-").FullName;
    private readonly Vault _vault;

    public VariableItemTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        Set("billing", "dev", "TOKEN");
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_variable_keypaste_creates_is_its_own_item_in_each_stage()
    {
        Set("billing", "prod", "TOKEN");
        Set("shop", "dev", "TOKEN");

        Assert.Equal(["env/billing/TOKEN billing/dev", "env/billing/TOKEN (2) billing/prod", "env/shop/TOKEN shop/dev"], Read());
        Assert.All(_vault.ReadVariableItems(), item => Assert.Equal(32, item.Name.Uuid!.Length));
        Assert.Equal([new ProjectMembership("billing", "dev")], _vault.VariableStages(_token));
    }

    [Fact]
    public void Its_stages_come_dev_first_protected_last_and_its_own_project_before_another()
    {
        Assert.True(_vault.AddTag(_token, "env:billing:prod"));
        Assert.True(_vault.AddTag(_token, "env:apps"));
        Assert.True(_vault.AddTag(_token, "env:billing:staging"));

        Assert.Equal(["env/billing/TOKEN billing/dev billing/staging billing/prod apps/dev"], Read());
    }

    /// <summary>A login, database or other item a project only uses stays an item, wherever it sits and whatever it is tagged.</summary>
    [Fact]
    public void An_item_a_project_only_uses_is_none()
    {
        Add("", "github", "API_TOKEN", "env:billing");
        Add("", "DB_URL", "DB_URL", "env:billing");
        Add("Work", "stripe", "STRIPE_KEY", "env:billing:prod");
        Add("env/billing", "Postgres", "DATABASE_URL", "env:billing");
        Add("env/billing/nested", "NESTED", "NESTED", "env:billing");
        Add("env", "ROOTED", "ROOTED", "env:billing");

        Assert.Equal(["env/billing/TOKEN billing/dev"], Read());
        Assert.Empty(_vault.VariableStages(new EntryName("env/billing", "Postgres"))!);
        Assert.Null(_vault.VariableStages(new EntryName("env/billing", "GONE")));
    }

    /// <summary>Nothing becomes unreachable: an item its tag no longer puts in its folder's project is an item again.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("env:billing:Prod")]
    [InlineData("ENV:billing")]
    [InlineData("env:billing:dev:more")]
    [InlineData("env:gone")]
    public void A_removed_broken_or_mismatched_tag_ends_it(string? tag)
    {
        Assert.True(_vault.RemoveTags(_token, ["env:billing"]));

        if (tag is not null)
        {
            Assert.True(_vault.AddTag(_token, tag));
        }

        Assert.Empty(_vault.ReadVariableItems());
        Assert.Empty(_vault.VariableStages(_token)!);
    }

    [Fact]
    public void A_file_variable_a_note_and_a_lower_case_name_are_still_variables()
    {
        Add("env/billing", "DEPLOY_KEY", null, "env:billing");
        Assert.True(_vault.AddAttachment(new EntryName("env/billing", "DEPLOY_KEY"), "DEPLOY_KEY", new MemoryStream([1, 2, 3]), out _));
        Add("env/billing", "npm_config_registry", "npm_config_registry", "env:billing");
        Assert.True(_vault.UpdateEntry(_vault.Find(_token)! with { Notes = "rotate in May" }));

        Assert.Equal(["DEPLOY_KEY", "TOKEN", "npm_config_registry"], _vault.ReadVariableItems().Select(item => item.Name.Title).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_item_retitled_away_from_its_variable_is_an_item_again()
    {
        Assert.Equal(OrganizeOutcome.Renamed, _vault.RenameEntry(_token, "Billing token", out _));

        Assert.Empty(_vault.ReadVariableItems());
    }

    [Fact]
    public void Trash_holds_none_and_a_restore_makes_it_one_again()
    {
        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(_token, out var recycled));
        Assert.Empty(_vault.ReadVariableItems());

        Assert.Equal(RestoreOutcome.Restored, _vault.RestoreRecycled(recycled));
        Assert.Equal(["env/billing/TOKEN billing/dev"], Read());
    }

    [Fact]
    public void A_renamed_project_keeps_its_variables()
    {
        Assert.True(ProjectRename.Preview(_vault, "billing", "payments").TryApply(_vault, out var problem), problem);

        Assert.Equal(["env/payments/TOKEN payments/dev"], Read());
    }

    [Fact]
    public void A_variable_and_a_removed_tag_from_another_computer_keep_the_rule_after_a_merge()
    {
        _vault.Save();

        using (var other = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Null(new EnvStore(other).Set("billing", "staging", "FROM_ELSEWHERE", "synced-value").Refusal);
            Assert.True(other.RemoveTags(_token, ["env:billing"]));
            other.Save();
        }

        Set("billing", "dev", "FROM_HERE");
        var merge = _vault.MergeAnotherSave();
        using var merged = merge.Copy!;
        Assert.Equal(VaultMergeSaveOutcome.Saved, merge.Outcome);

        Assert.Equal(["env/billing/FROM_ELSEWHERE billing/staging", "env/billing/FROM_HERE billing/dev"], Read(merged).Order(StringComparer.Ordinal));
        Assert.NotNull(merged.Find(_token));
    }

    private List<string> Read(Vault? vault = null) =>
        [.. (vault ?? _vault).ReadVariableItems().Select(item => $"{item.Name.GroupPath}/{item.Name.Title} {string.Join(' ', item.Stages)}")];

    private void Set(string project, string stage, string key) =>
        Assert.Null(new EnvStore(_vault).Set(project, stage, key, "value-of-" + stage).Refusal);

    private void Add(string groupPath, string title, string? field, string tag)
    {
        var name = new EntryName(groupPath, title);
        _vault.AddEntry(new VaultEntry { GroupPath = groupPath, Title = title, Username = "ada" });
        Assert.True(_vault.AddTag(name, tag));

        if (field is not null)
        {
            Assert.True(_vault.SetFields(name, [new FieldWrite(field, "field-secret")]));
        }
    }
}
