using Keypaste.Core.Browser;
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
        Assert.Equal([new ProjectMembership("billing", "dev")], _vault.ReadVariableItem(_token)!.Stages);
        Assert.All(_vault.ReadVariableItems(), item => Assert.Equal("TOKEN", item.Variable));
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
        Assert.Null(_vault.ReadVariableItem(new EntryName("env/billing", "Postgres")));
        Assert.Null(_vault.ReadVariableItem(new EntryName("env/billing", "GONE")));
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
        Assert.Null(_vault.ReadVariableItem(_token));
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

    /// <summary>A browser is offered a variable's item by its website as any other item's, so its page keeps the choice to hide it.</summary>
    [Fact]
    public void A_variable_with_a_website_is_offered_to_its_page_until_it_is_hidden()
    {
        Assert.True(_vault.UpdateEntry(_vault.Find(_token)! with { Url = "https://api.example.com" }));
        _vault.Save();
        Assert.Equal(["env/billing/TOKEN billing/dev"], Read());
        Assert.Equal("TOKEN", Assert.Single(Offered()).Name.Title);

        Assert.True(_vault.SetHiddenFromBrowsers(_token, true));
        _vault.Save();
        Assert.Empty(Offered());

        IReadOnlyList<BrowserItem> Offered()
        {
            Assert.True(LoginLookup.TryRead("https://api.example.com/login", null, httpAuthentication: false, out var page, out _));
            Assert.Equal(SavedRead.Current, _vault.ReadSavedBrowserItems(out var items));
            return LoginCandidates.Of(page, items!, DateTimeOffset.UnixEpoch).Candidates;
        }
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

    /// <summary>An item titled with a name no project takes as a variable is no variable: its own standard fields are none.</summary>
    [Theory]
    [InlineData("URL")]
    [InlineData("URL (2)")]
    [InlineData("Notes")]
    [InlineData("Password")]
    public void An_item_titled_as_a_standard_field_is_none_as_its_project_lists_none(string title)
    {
        Add("env/billing", title, null, "env:billing");
        Assert.True(_vault.UpdateEntry(_vault.Find(new EntryName("env/billing", title))! with { Url = "https://example.com", Notes = "a note", Password = "a-password" }));

        Assert.Equal(["env/billing/TOKEN billing/dev"], Read());
        Assert.Empty(_vault.ReadEnvSnapshot().Entries.Single(entry => entry.Name.Title == title).VariableFields("billing"));
    }

    /// <summary>Every item the rule calls a variable is one its project lists, and none it lists as a variable's own is missed, over the names that have differed.</summary>
    [Fact]
    public void The_rule_and_the_projects_list_read_the_same_fields()
    {
        foreach (var title in new[] { "URL", "URL (2)", "UserName", "NOTES", "KPEX_ONE", "PATH", "lower_case", "API_KEY (3)" })
        {
            Add("env/billing", title, null, "env:billing");
            var name = new EntryName("env/billing", title);
            var field = title.Split(' ')[0];

            if (FieldNameRules.IsWritable(field, out _))
            {
                Assert.True(_vault.SetFields(name, [new FieldWrite(field, "field-secret")]));
            }

            Assert.True(_vault.AddAttachment(name, "readme.txt", new MemoryStream([1]), out _));
        }

        var listed = _vault.ReadEnvSnapshot().Entries.Where(entry => entry.VariableFields("billing").Any() || entry.VariableFiles("billing").Any()).Select(entry => entry.Name.Title);
        Assert.Equal(listed.Order(StringComparer.Ordinal), _vault.ReadVariableItems().Select(item => item.Name.Title).Order(StringComparer.Ordinal));
    }

    /// <summary>Removing a stage's only variable keeps its emptied item, so the stage stays: it is still the project's own until something is put in it.</summary>
    [Fact]
    public void The_empty_item_that_keeps_a_stage_stays_the_projects_until_it_holds_something()
    {
        Set("billing", "prod", "TOKEN");
        var kept = new EntryName("env/billing", "TOKEN (2)");
        Assert.Equal(EnvRemoveOutcome.FieldRemoved, new EnvStore(_vault).Remove("billing", "prod", "TOKEN").Outcome);

        string[] both = ["env/billing/TOKEN billing/dev", "env/billing/TOKEN (2) billing/prod"];
        Assert.Equal(both, Read());

        foreach (var filled in new Func<VaultEntry, VaultEntry>[] { item => item with { Notes = "a note" }, item => item with { Password = "p" }, item => item with { Username = "u" }, item => item with { Url = "https://example.com" } })
        {
            var empty = _vault.Find(kept)!;
            Assert.True(_vault.UpdateEntry(filled(empty)));
            Assert.Equal(both[..1], Read());
            Assert.True(_vault.UpdateEntry(empty));
            Assert.Equal(both, Read());
        }

        Assert.True(_vault.SetFields(kept, [new FieldWrite("Region", "eu", Protect: false)]));
        Assert.Equal(both[..1], Read());
        Assert.True(_vault.RemoveField(kept, "Region"));
        Assert.True(_vault.AddAttachment(kept, "readme.txt", new MemoryStream([1]), out _));
        Assert.Equal(both[..1], Read());
    }

    /// <summary>The number goes only while the stages tell two of a name apart: in one stage each keeps its title, read in the list or alone.</summary>
    [Fact]
    public void Two_of_a_name_in_the_same_stages_keep_their_stored_titles()
    {
        Set("billing", "prod", "TOKEN");
        Set("billing", "staging", "TOKEN");
        var second = new EntryName("env/billing", "TOKEN (2)");
        Assert.Equal(["TOKEN", "TOKEN", "TOKEN"], Shown());

        Assert.True(_vault.RemoveTags(second, ["env:billing:prod"]));
        Assert.True(_vault.AddTag(second, "env:billing"));
        Assert.Equal(["TOKEN", "TOKEN (2)", "TOKEN"], Shown());

        // One more stage tells them apart again, and the same stages in another order do not.
        Assert.True(_vault.AddTag(second, "env:shop"));
        Assert.Equal(["TOKEN", "TOKEN", "TOKEN"], Shown());
        Assert.True(_vault.RemoveTags(_token, ["env:billing"]));
        Assert.True(_vault.AddTag(_token, "env:shop"));
        Assert.True(_vault.AddTag(_token, "env:billing"));
        Assert.Equal(["TOKEN", "TOKEN (2)", "TOKEN"], Shown());
    }

    /// <summary>Several stages are named by how many and where, so two of a name with as many stages in one project read alike and keep their titles.</summary>
    [Fact]
    public void Two_of_a_name_whose_stages_read_alike_in_short_keep_their_stored_titles()
    {
        Set("billing", "prod", "TOKEN");
        Assert.True(_vault.AddTag(_token, "env:billing:staging"));
        Assert.True(_vault.AddTag(new EntryName("env/billing", "TOKEN (2)"), "env:billing:qa"));
        Assert.Equal(["TOKEN", "TOKEN (2)"], Shown());
        Assert.All(_vault.ReadVariableItems(), item => Assert.Equal(new StageSummary(2, 1, "billing", null), item.Where));

        Assert.True(_vault.AddTag(_token, "env:shop"));
        Assert.Equal(["TOKEN", "TOKEN"], Shown());
        Assert.Equal(new StageSummary(3, 2, null, null), _vault.ReadVariableItem(_token)!.Where);
    }

    /// <summary>An item of the same title in Trash, or one that is no variable, takes no name from a variable.</summary>
    [Fact]
    public void Only_another_live_variable_keeps_the_number()
    {
        Set("billing", "prod", "TOKEN");
        var second = new EntryName("env/billing", "TOKEN (2)");
        Assert.True(_vault.RemoveTags(second, ["env:billing:prod"]));
        Assert.True(_vault.AddTag(second, "env:billing"));
        Assert.Equal(["TOKEN", "TOKEN (2)"], Shown());

        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(_token, out _));
        Assert.Equal(["TOKEN"], Shown());
    }

    private List<string> Shown() =>
        [.. _vault.ReadVariableItems().Select(item =>
        {
            Assert.Equal(item.Variable, _vault.ReadVariableItem(item.Name)!.Variable);
            return item.Variable;
        })];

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
