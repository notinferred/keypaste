using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Deleting an environment sends its own items to Trash and untags every other item, renaming it rewrites its tags and its
/// own group so its own items stay its own, and each says first exactly what it does and writes nothing when the vault
/// changed since; removing one stage does the same to that stage alone.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectEditsTests : IDisposable
{
    private static readonly EntryName _stripe = new("services", "Stripe");
    private static readonly EntryName _shared = new("env/acme", "shared");
    private static readonly EntryName _outside = new("work", "Outside");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-project-edits-").FullName;
    private readonly Vault _vault;

    public ProjectEditsTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        ProjectVariables.Set(_vault, "acme", "API_KEY", "dev-key");
        ProjectVariables.Set(_vault, "acme", "prod", "API_KEY", "prod-key");
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
        Assert.True(_vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "sk")]));
        Assert.True(_vault.AddTag(_stripe, "env:acme"));
        Assert.True(_vault.AddTag(_stripe, "env:acme:prod"));
        Assert.True(_vault.AddTag(_stripe, "finance"));
        _vault.AddEntry(new VaultEntry { GroupPath = _shared.GroupPath, Title = _shared.Title });
        Assert.True(_vault.AddTag(_shared, "env:acme"));
        Assert.True(_vault.AddTag(_shared, "env:other"));
    }

    /// <summary>An item in no project whose field holds <paramref name="value"/>.</summary>
    private void Refer(string value)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = _outside.GroupPath, Title = _outside.Title });
        Assert.True(_vault.SetFields(_outside, [new FieldWrite("KEY", value)]));
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Deleting_trashes_its_own_items_and_untags_the_rest()
    {
        var deletion = ProjectDeletion.Preview(_vault, "acme");

        Assert.Equal([ProjectVariables.Home("acme", "dev"), ProjectVariables.Home("acme", "prod")], deletion.ToTrash.OrderBy(entry => entry.Title, StringComparer.Ordinal));
        Assert.Equal(["Stripe", "shared"], deletion.ToUntag.Select(kept => kept.Entry.Title).Order(StringComparer.Ordinal));

        Assert.True(deletion.TryApply(_vault, out var problem), problem);

        Assert.Null(_vault.Find(ProjectVariables.Home("acme", "dev")));
        Assert.Equal(2, _vault.ReadRecycled().Count);
        Assert.Equal(["finance"], _vault.Tags(_stripe));
        Assert.Equal("sk", _vault.ReadField(_stripe, "STRIPE_KEY"));
        Assert.Equal(["env:other"], _vault.Tags(_shared));
        Assert.DoesNotContain(ProjectCatalog.Read(_vault).Projects, project => project.Name == "acme");
    }

    [Fact]
    public void A_deletion_shown_before_the_vault_changed_writes_nothing()
    {
        var deletion = ProjectDeletion.Preview(_vault, "acme");
        Assert.True(_vault.AddTag(_stripe, "env:acme:staging"));

        Assert.False(deletion.TryApply(_vault, out var problem));
        Assert.Contains("changed since this was shown", problem, StringComparison.Ordinal);
        Assert.NotNull(_vault.Find(ProjectVariables.Home("acme", "dev")));
    }

    [Fact]
    public void Renaming_rewrites_its_tags_and_group_so_its_own_items_stay_its_own()
    {
        Assert.Null(new EnvStore(_vault).Set("acme", "dev", "api_url", "https://api").Refusal);
        var rename = ProjectRename.Preview(_vault, "acme", "billing");

        Assert.Null(rename.Refusal);
        Assert.True(rename.MovesGroup);
        Assert.Equal(5, rename.Retagged.Count);

        Assert.True(rename.TryApply(_vault, out var problem), problem);
        _vault.Save();

        Assert.Equal(["env:billing", "env:billing:prod", "finance"], _vault.Tags(_stripe)!.Order(StringComparer.Ordinal));
        Assert.Equal(["env:billing"], _vault.Tags(ProjectVariables.Home("billing", "dev")));
        Assert.Equal(["env:billing", "env:other"], _vault.Tags(new EntryName("env/billing", "shared"))!.Order(StringComparer.Ordinal));
        Assert.Equal(
            [new EnvVariable("API_KEY", "dev-key"), new EnvVariable("STRIPE_KEY", "sk"), new EnvVariable("api_url", "https://api")],
            EnvResolution.Resolve(_vault, "billing", TimeProvider.System).Variables);
        Assert.DoesNotContain(ProjectCatalog.Read(_vault).Projects, project => project.Name == "acme");
    }

    [Theory]
    [InlineData("other", "already a project")]
    [InlineData("acme", "the one it has")]
    [InlineData("a/b", "project name")]
    public void A_rename_to_a_name_no_project_can_take_is_refused_and_writes_nothing(string renamed, string reason)
    {
        var rename = ProjectRename.Preview(_vault, "acme", renamed);

        Assert.Contains(reason, rename.Refusal, StringComparison.Ordinal);
        Assert.False(rename.TryApply(_vault, out _));
        Assert.Equal(["env:acme", "env:acme:prod", "finance"], _vault.Tags(_stripe)!.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Renaming_a_stage_rewrites_its_tags_leaves_titles_and_says_it_becomes_protected()
    {
        var rename = StageRename.Preview(_vault, "acme", "prod", "qa");
        Assert.Null(rename.Refusal);
        Assert.False(rename.BecomesProtected);
        Assert.Equal(2, rename.Retagged.Count);

        Assert.True(rename.TryApply(_vault, out var problem), problem);
        _vault.Save();

        Assert.Equal(["env:acme", "env:acme:qa", "finance"], _vault.Tags(_stripe)!.Order(StringComparer.Ordinal));
        Assert.Equal(["env:acme:qa"], _vault.Tags(ProjectVariables.Home("acme", "prod")));
        Assert.Equal(
            [new EnvVariable("API_KEY", "prod-key"), new EnvVariable("STRIPE_KEY", "sk")],
            EnvResolution.Resolve(_vault, "acme", "qa", TimeProvider.System).Variables);
        Assert.Equal(EnvOutcome.NoProfile, EnvResolution.List(_vault, "acme", "prod").Outcome);

        var back = StageRename.Preview(_vault, "acme", "qa", "production");
        Assert.True(back.BecomesProtected);
    }

    [Theory]
    [InlineData("dev", "local", "dev can't be renamed")]
    [InlineData("prod", "dev", "dev is already a stage of acme")]
    [InlineData("prod", "prod", "the one it has")]
    [InlineData("prod", "Bad Name", "not a stage name")]
    [InlineData("qa", "uat", "no item is in acme/qa")]
    public void A_stage_rename_that_is_not_sound_is_refused_and_writes_nothing(string stage, string renamed, string reason)
    {
        var rename = StageRename.Preview(_vault, "acme", stage, renamed);

        Assert.Contains(reason, rename.Refusal, StringComparison.Ordinal);
        Assert.False(rename.TryApply(_vault, out _));
        Assert.Contains("env:acme:prod", _vault.Tags(_stripe)!);
    }

    [Fact]
    public void A_stage_rename_to_an_existing_stage_is_refused()
    {
        ProjectVariables.Set(_vault, "acme", "staging", "API_KEY", "staging-key");

        Assert.Equal("staging is already a stage of acme", StageRename.Preview(_vault, "acme", "prod", "staging").Refusal);
    }

    [Fact]
    public void Removing_a_stage_trashes_its_own_items_and_untags_the_rest()
    {
        var home = ProjectVariables.Home("acme", "prod");
        var removal = StageRemoval.Preview(_vault, "acme", "prod");

        Assert.Null(removal.Refusal);
        Assert.Equal([home], removal.ToTrash);
        Assert.Equal([_stripe], removal.ToUntag.Select(kept => kept.Entry));
        Assert.True(removal.TryApply(_vault, out var problem), problem);

        Assert.Null(_vault.Find(home));
        Assert.Equal(["env:acme", "finance"], _vault.Tags(_stripe)!.Order(StringComparer.Ordinal));
        Assert.Equal("sk", _vault.ReadField(_stripe, "STRIPE_KEY"));
        Assert.Equal(EnvOutcome.NoProfile, EnvResolution.List(_vault, "acme", "prod").Outcome);
        Assert.Equal(["API_KEY", "STRIPE_KEY"], EnvResolution.List(_vault, "acme", "dev").Variables.Select(variable => variable.Key));
    }

    /// <summary>A yes for the removed stage ended with it, so the stage comes back as another, and a reference to the old ID still finds it.</summary>
    [Fact]
    public void Restoring_a_removed_stages_item_brings_the_stage_back_under_a_new_id()
    {
        ProjectRecords.Ensure(_vault, "acme");
        var before = ProdId();
        Assert.True(StageRemoval.Preview(_vault, "acme", "prod").TryApply(_vault, out _));

        Assert.Equal(RestoreOutcome.Restored, _vault.RestoreRecycled(Assert.Single(_vault.ReadRecycled()).Id));

        Assert.Equal("prod-key", EnvResolution.List(_vault, "acme", "prod").Variables.Single().Value);
        Assert.NotEqual(before, ProdId());
        Assert.Contains(new ProjectAlias(before, ProdId()), ProjectRecords.Find(_vault, "acme")!.Earlier);
    }

    [Fact]
    public void A_pick_in_a_stage_removed_and_made_again_is_kept_for_the_new_one()
    {
        ProjectRecords.Ensure(_vault, "acme");
        var before = ProdId();
        Assert.True(StageRemoval.Preview(_vault, "acme", "prod").TryApply(_vault, out _));
        ProjectVariables.Set(_vault, "acme", "prod", "API_KEY", "again");

        Assert.True(ProjectRecords.Pick(_vault, "acme", "prod", ProjectVariables.Home("acme", "prod"), "API_KEY"));
        Assert.NotEqual(before, ProdId());
        Assert.Equal(ProdId(), Assert.Single(ProjectRecords.Find(_vault, "acme")!.Picks).Stage);
    }

    private string ProdId()
    {
        var memberships = ProjectMemberships.Read(_vault);
        return memberships.StageIdsOf(memberships.IdsOf("acme").Single(), "prod").Single();
    }

    [Fact]
    public void An_own_item_in_another_stage_too_stays_when_one_is_removed()
    {
        var home = ProjectVariables.Home("acme", "prod");
        Assert.True(_vault.AddTag(home, "env:acme:staging"));

        var removal = StageRemoval.Preview(_vault, "acme", "prod");
        Assert.Empty(removal.ToTrash);
        Assert.True(removal.TryApply(_vault, out var problem), problem);

        Assert.Equal(["env:acme:staging"], _vault.Tags(home));
    }

    [Fact]
    public void An_own_item_another_stages_item_references_stays_and_so_does_what_it_references()
    {
        var store = new EnvStore(_vault);
        Assert.Null(store.Set("acme", "prod", "ROOT", "root").Refusal);
        Assert.Null(store.Set("acme", "prod", "ALONE", "alone").Refusal);
        var held = _vault.ReadTags().Select(tagged => tagged.Name).ToList();
        var middle = held.Single(entry => entry.Title == "ROOT");
        var root = held.Single(entry => entry == ProjectVariables.Home("acme", "prod"));
        Assert.True(_vault.SetFields(middle, [new FieldWrite("ROOT", FieldReferences.To(root, "API_KEY"))]));
        Assert.True(_vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", FieldReferences.To(middle, "ROOT"))]));

        var removal = StageRemoval.Preview(_vault, "acme", "prod");
        Assert.Equal(["ALONE"], removal.ToTrash.Select(entry => entry.Title));
        Assert.True(removal.TryApply(_vault, out var problem), problem);

        var followed = _vault.FollowReference(_stripe, "STRIPE_KEY");
        Assert.Null(followed?.Refusal);
        Assert.Equal(root, followed?.Source);
    }

    [Fact]
    public void An_own_item_referenced_from_outside_stays_when_its_project_is_deleted()
    {
        var held = _vault.ReadTags().Select(tagged => tagged.Name).Single(entry => entry == ProjectVariables.Home("acme", "prod"));
        Refer(FieldReferences.To(held, "API_KEY"));

        var deletion = ProjectDeletion.Preview(_vault, "acme");
        Assert.Equal([ProjectVariables.Home("acme", "dev")], deletion.ToTrash);
        Assert.True(deletion.TryApply(_vault, out var problem), problem);

        Assert.Null(_vault.FollowReference(_outside, "KEY")?.Refusal);
        Assert.Empty(_vault.Tags(held)!);
        Assert.DoesNotContain(ProjectCatalog.Read(_vault).Projects, project => project.Name == "acme");
    }

    /// <summary>A reference that finds its item by text is one keypaste does not follow, and KeePass apps do.</summary>
    [Theory]
    [InlineData("{REF:P@T:Signing root}")]
    [InlineData("{ref:p@t:signing}")]
    [InlineData("Bearer {REF:P@T:\"root\"} and more")]
    [InlineData("{REF:P@U:deploy-bot}")]
    [InlineData("{REF:P@O:held-elsewhere}")]
    public void An_own_item_a_reference_finds_by_its_text_stays(string reference)
    {
        var own = new EntryName(EnvConvention.GroupPath("acme"), "Signing root");
        _vault.AddEntry(new VaultEntry { GroupPath = own.GroupPath, Title = own.Title, Username = "deploy-bot", Password = "p" });
        Assert.True(_vault.SetFields(own, [new FieldWrite("NOTE", "held-elsewhere")]));
        Assert.True(_vault.AddTag(own, "env:acme:prod"));

        Assert.Contains(own, StageRemoval.Preview(_vault, "acme", "prod").ToTrash);
        Refer(reference);

        Assert.DoesNotContain(own, StageRemoval.Preview(_vault, "acme", "prod").ToTrash);
        Assert.DoesNotContain(own, ProjectDeletion.Preview(_vault, "acme").ToTrash);
    }

    [Theory]
    [InlineData("{REF:P@T:Some other}")]
    [InlineData("{REF:P@U:Signing root}")]
    [InlineData("Signing root")]
    public void Text_that_finds_no_own_item_keeps_none(string value)
    {
        Refer(value);

        Assert.Contains(ProjectVariables.Home("acme", "prod"), StageRemoval.Preview(_vault, "acme", "prod").ToTrash);
    }

    /// <summary>An item kept for its reference is still there, untagged, and a new project of the name leaves it alone.</summary>
    [Fact]
    public void A_new_project_of_the_deleted_name_never_writes_into_an_item_that_stayed()
    {
        var held = _vault.ReadTags().Select(tagged => tagged.Name).Single(entry => entry == ProjectVariables.Home("acme", "dev"));
        Refer(FieldReferences.To(held, "API_KEY"));
        Assert.True(ProjectDeletion.Preview(_vault, "acme").TryApply(_vault, out var problem), problem);

        Assert.Null(new EnvStore(_vault).Set("acme", "dev", "API_KEY", "new").Refusal);

        Assert.Equal("dev-key", _vault.ReadField(held, "API_KEY"));
        Assert.Equal("new", EnvResolution.List(_vault, "acme", "dev").Variables.Single().Value);
    }

    /// <summary>An item leaves protection when the edit takes its last protecting tag, and only then.</summary>
    [Fact]
    public void Items_left_in_no_protected_stage_are_named()
    {
        Assert.Equal([_stripe], StageRemoval.Preview(_vault, "acme", "prod").Loosened);
        Assert.Equal([_stripe], ProjectDeletion.Preview(_vault, "acme").Loosened);

        var shown = StageRemoval.Preview(_vault, "acme", "prod");
        Assert.True(_vault.AddTag(_stripe, "env:other:prod"));

        Assert.Empty(StageRemoval.Preview(_vault, "acme", "prod").Loosened);
        Assert.Empty(ProjectDeletion.Preview(_vault, "acme").Loosened);
        Assert.False(shown.TryApply(_vault, out _));
    }

    /// <summary>Two own items of one name, only one of them referenced: that one stays untagged and the other goes.</summary>
    [Fact]
    public void Of_two_own_items_of_one_name_only_the_referenced_one_stays()
    {
        var home = ProjectVariables.Home("acme", "prod");
        var kept = _vault.ReadTags().Select(tagged => tagged.Name).Single(entry => entry == home);
        _vault.AddEntry(new VaultEntry { GroupPath = home.GroupPath, Title = home.Title });
        _vault.Save();
        Assert.Equal(SavedRead.Current, _vault.ReadSavedIndex(showsUsername: false, showsLinkedHosts: false, out var index));
        var twin = index!.Select(item => item.Listing.Name).Single(entry => entry == home && entry.Uuid != kept.Uuid);
        Assert.True(_vault.AddTag(twin, "env:acme:prod"));
        Refer(FieldReferences.To(kept, "API_KEY"));

        var removal = StageRemoval.Preview(_vault, "acme", "prod");

        Assert.Equal([twin.Uuid], removal.ToTrash.Select(entry => entry.Uuid));
        Assert.Contains(kept.Uuid, removal.ToUntag.Select(member => member.Entry.Uuid));
    }

    /// <summary>Two items of one name in the project's own group are each reached by its UUID, so a rename moves and tags both.</summary>
    [Fact]
    public void Renaming_a_project_reaches_both_of_two_own_items_of_one_name()
    {
        var twin = ProjectVariables.AddTwin(_vault, "acme", "prod", "TWIN_KEY", "twin");
        var home = _vault.ReadTags().Select(tagged => tagged.Name).Single(entry => entry == twin && entry.Uuid != twin.Uuid);

        Assert.True(ProjectRename.Preview(_vault, "acme", "billing").TryApply(_vault, out var problem), problem);

        Assert.Equal(["env:billing:prod"], _vault.Tags(home));
        Assert.Equal(["env:billing:prod"], _vault.Tags(twin));
        Assert.All((string[])[home.Uuid!, twin.Uuid!], uuid => Assert.Equal("env/billing", _vault.ReadEntries().Single(entry => entry.Uuid == uuid).GroupPath));
        Assert.DoesNotContain(ProjectCatalog.Read(_vault).Projects, project => project.Name == "acme");
    }

    [Theory]
    [InlineData("dev", "dev can't be removed")]
    [InlineData("qa", "no item is in acme/qa")]
    public void A_stage_removal_that_is_not_sound_is_refused_and_writes_nothing(string stage, string reason)
    {
        var removal = StageRemoval.Preview(_vault, "acme", stage);

        Assert.Contains(reason, removal.Refusal, StringComparison.Ordinal);
        Assert.False(removal.TryApply(_vault, out _));
        Assert.NotNull(_vault.Find(ProjectVariables.Home("acme", "dev")));
        Assert.Empty(_vault.ReadRecycled());
    }

    [Fact]
    public void A_stage_removal_shown_before_the_vault_changed_writes_nothing()
    {
        var removal = StageRemoval.Preview(_vault, "acme", "prod");
        Assert.True(_vault.AddTag(_shared, "env:acme:prod"));

        Assert.False(removal.TryApply(_vault, out var problem));
        Assert.Contains("changed since this was shown", problem, StringComparison.Ordinal);
        Assert.NotNull(_vault.Find(ProjectVariables.Home("acme", "prod")));
    }

    [Fact]
    public void A_folders_references_and_its_mapping_follow_a_rename_when_asked()
    {
        var file = Path.Combine(_directory, EnvReferenceFile.FileName);
        File.WriteAllText(file, "# kept\nAPI_KEY=kp://acme/dev/API_KEY\nOTHER=kp://acmeish/dev/OTHER\nQUOTED=\"kp://acme/prod/API_KEY\"\nPLAIN=value\n");

        Assert.Equal(2, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out var text, out _));
        Assert.True(ProjectReferenceRename.TryWrite(file, text, out var error), error);
        Assert.Equal("# kept\nAPI_KEY=kp://billing/dev/API_KEY\nOTHER=kp://acmeish/dev/OTHER\nQUOTED=\"kp://billing/prod/API_KEY\"\nPLAIN=value\n", File.ReadAllText(file));

        File.WriteAllText(file, "API_KEY=kp://billing/prod/API_KEY\nOTHER=kp://billing/dev/OTHER\n");
        Assert.Equal(1, ProjectReferenceRename.PlanStage(_vault, file, "billing", "prod", "qa", out var staged, out _));
        Assert.Equal("API_KEY=kp://billing/qa/API_KEY\nOTHER=kp://billing/dev/OTHER\n", staged);

    }

    [Fact]
    public void A_file_that_cant_be_read_says_why_and_a_missing_one_is_nothing_to_rename()
    {
        var file = Path.Combine(_directory, EnvReferenceFile.FileName);

        Assert.Equal(0, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out _, out var problem));
        Assert.Empty(problem);

        File.WriteAllBytes(file, [0x41, 0x3D, 0xC3, 0x28]);
        Assert.Equal(0, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out var text, out problem));
        Assert.Empty(text);
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void A_sealed_files_project_line_follows_a_rename_and_the_file_is_sealed_again()
    {
        var file = Path.Combine(_directory, EnvReferenceFile.FileName);
        var made = FolderSeal.New(_vault, "acme");
        _vault.Save();
        File.WriteAllText(file, SealedEnvFile.Write(ProjectSealKey.Current(_vault, made.Record!)!.Key, ProjectSealKey.Current(_vault, made.Record!)!.Id, "acme", made.Record!.Id, ["KEY=kp://acme/API_KEY"]));

        Assert.True(ProjectRename.Preview(_vault, "acme", "billing").TryApply(_vault, out var problem), problem);
        Assert.Equal(2, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out var text, out _));
        Assert.True(ProjectReferenceRename.TryWrite(file, text, out var error), error);

        Assert.StartsWith($"[billing id={made.Record.Id}]\nKEY=kp://billing/API_KEY\n# keypaste-seal: 1 ", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(File.ReadAllBytes(file), out var sealedFile, out _));
        Assert.Equal(EnvSealCheck.Verified, sealedFile!.TryVerify(_vault, out _, out _));
    }

    [Fact]
    public void A_rename_never_seals_a_file_whose_seal_did_not_hold()
    {
        var file = Path.Combine(_directory, EnvReferenceFile.FileName);
        var made = FolderSeal.New(_vault, "acme");
        _vault.Save();
        File.WriteAllText(file, made.Text!.Replace("\n#", "\nEXTRA=kp://acme/API_KEY\n#", StringComparison.Ordinal));

        Assert.Equal(1, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out var text, out _));

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(System.Text.Encoding.UTF8.GetBytes(text), out var sealedFile, out _));
        Assert.Equal(EnvSealCheck.Broken, sealedFile!.TryVerify(_vault, out _, out _));
    }
}
