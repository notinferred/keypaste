using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Deleting an environment sends its own items to Trash and untags every other item, renaming it rewrites its tags and its
/// own group so its own items stay its own, and each says first exactly what it does and writes nothing when the vault
/// changed since.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectEditsTests : IDisposable
{
    private static readonly EntryName _stripe = new("services", "Stripe");
    private static readonly EntryName _shared = new("env/acme", "shared");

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

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Deleting_trashes_its_own_items_untags_the_rest_and_says_so_first()
    {
        var deletion = ProjectDeletion.Preview(_vault, "acme");

        Assert.Equal([EnvStore.HomeEntry("acme", "dev"), EnvStore.HomeEntry("acme", "prod")], deletion.ToTrash.OrderBy(entry => entry.Title, StringComparer.Ordinal));
        Assert.Equal(["Stripe", "shared"], deletion.ToUntag.Select(kept => kept.Entry.Title).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["2 items move to Trash: env/acme/.env, env/acme/.env.prod.", "'Stripe' stays, untagged (env:acme, env:acme:prod).", "'shared' stays, untagged (env:acme)."],
            deletion.Describe().OrderBy(line => line.StartsWith('2') ? 0 : line.Contains("Stripe", StringComparison.Ordinal) ? 1 : 2));

        Assert.True(deletion.TryApply(_vault, out var problem), problem);

        Assert.Null(_vault.Find(EnvStore.HomeEntry("acme", "dev")));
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
        Assert.NotNull(_vault.Find(EnvStore.HomeEntry("acme", "dev")));
    }

    [Fact]
    public void Renaming_rewrites_its_tags_and_group_so_its_own_items_stay_its_own()
    {
        ProjectVariables.Set(_vault, "acme", "api_url", "https://api");
        var rename = ProjectRename.Preview(_vault, "acme", "billing");

        Assert.Null(rename.Refusal);
        Assert.True(rename.MovesGroup);
        Assert.Equal(["4 items are tagged env:billing in place of env:acme.", "The group env/acme becomes env/billing."], rename.Describe());

        Assert.True(rename.TryApply(_vault, out var problem), problem);
        _vault.Save();

        Assert.Equal(["env:billing", "env:billing:prod", "finance"], _vault.Tags(_stripe)!.Order(StringComparer.Ordinal));
        Assert.Equal(["env:billing"], _vault.Tags(EnvStore.HomeEntry("billing", "dev")));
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
    public void Renaming_a_stage_rewrites_its_tags_and_retitles_its_home_and_says_it_becomes_protected()
    {
        var rename = StageRename.Preview(_vault, "acme", "prod", "qa");
        Assert.Null(rename.Refusal);
        Assert.False(rename.BecomesProtected);
        Assert.Equal(
            ["2 items are tagged env:acme:qa in place of env:acme:prod.", "env/acme/.env.prod becomes env/acme/.env.qa.", "qa is not a protected name: prod's values stop being asked about every time."],
            rename.Describe());

        Assert.True(rename.TryApply(_vault, out var problem), problem);
        _vault.Save();

        Assert.Equal(["env:acme", "env:acme:qa", "finance"], _vault.Tags(_stripe)!.Order(StringComparer.Ordinal));
        Assert.Null(_vault.Find(EnvStore.HomeEntry("acme", "prod")));
        Assert.Equal(["env:acme:qa"], _vault.Tags(EnvStore.HomeEntry("acme", "qa")));
        Assert.Equal(
            [new EnvVariable("API_KEY", "prod-key"), new EnvVariable("STRIPE_KEY", "sk")],
            EnvResolution.Resolve(_vault, "acme", "qa", TimeProvider.System).Variables);
        Assert.Equal(EnvOutcome.NoProfile, EnvResolution.List(_vault, "acme", "prod").Outcome);

        var back = StageRename.Preview(_vault, "acme", "qa", "production");
        Assert.True(back.BecomesProtected);
        Assert.Contains("production is a protected name: every release of it through an agent, a token or a terminal is asked every time.", back.Describe());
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
    public void A_folders_references_and_its_mapping_follow_a_rename_when_asked()
    {
        var file = Path.Combine(_directory, EnvReferenceFile.FileName);
        File.WriteAllText(file, "# kept\nAPI_KEY=kp://acme/dev/API_KEY\nOTHER=kp://acmeish/dev/OTHER\nQUOTED=\"kp://acme/prod/API_KEY\"\nPLAIN=value\n");

        Assert.Equal(2, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out var text));
        Assert.True(ProjectReferenceRename.TryWrite(file, text, out var error), error);
        Assert.Equal("# kept\nAPI_KEY=kp://billing/dev/API_KEY\nOTHER=kp://acmeish/dev/OTHER\nQUOTED=\"kp://billing/prod/API_KEY\"\nPLAIN=value\n", File.ReadAllText(file));

        File.WriteAllText(file, "API_KEY=kp://billing/prod/API_KEY\nOTHER=kp://billing/dev/OTHER\n");
        Assert.Equal(1, ProjectReferenceRename.PlanStage(_vault, file, "billing", "prod", "qa", out var staged));
        Assert.Equal("API_KEY=kp://billing/qa/API_KEY\nOTHER=kp://billing/dev/OTHER\n", staged);

        var vault = Path.Combine(_directory, "vault.kdbx");
        IReadOnlyList<ProjectMapping> mappings = [new ProjectMapping(vault, "acme", _directory) { Stage = "prod" }];
        var renamed = ProjectMappings.Rename(mappings, vault, "acme", "billing");
        Assert.Equal(("billing", _directory, "prod"), (renamed[0].Project, renamed[0].Directory, renamed[0].Stage));
        Assert.Empty(ProjectMappings.Remove(renamed, vault, "billing"));
    }

    [Fact]
    public void A_sealed_files_project_line_follows_a_rename_and_the_file_is_sealed_again()
    {
        var file = Path.Combine(_directory, EnvReferenceFile.FileName);
        var made = FolderSeal.New(_vault, "acme");
        _vault.Save();
        File.WriteAllText(file, SealedEnvFile.Write(ProjectSealKey.Current(_vault, made.Record!)!.Key, ProjectSealKey.Current(_vault, made.Record!)!.Id, "acme", made.Record!.Id, ["KEY=kp://acme/API_KEY"]));

        Assert.True(ProjectRename.Preview(_vault, "acme", "billing").TryApply(_vault, out var problem), problem);
        Assert.Equal(2, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out var text));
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

        Assert.Equal(1, ProjectReferenceRename.Plan(_vault, file, "acme", "billing", out var text));

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(System.Text.Encoding.UTF8.GetBytes(text), out var sealedFile, out _));
        Assert.Equal(EnvSealCheck.Broken, sealedFile!.TryVerify(_vault, out _, out _));
    }
}
