using System.Text;
using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A reference file resolves whole or not at all, each value under the file's name for it, and a refusal holds no value.</summary>
[Trait("Level", "Integration")]
public sealed class EnvReferenceResolutionTests : IDisposable
{
    private const string _devDb = "postgres://dev-sentinel@db/app";
    private const string _stagingDb = "postgres://staging-sentinel@db/app";
    private const string _awsUser = "aws-user-sentinel";
    private const string _tokenVerifier = "verifier-sentinel";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-reference-resolution-").FullName;
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 9, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly Vault _vault;

    public EnvReferenceResolutionTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(created, "acme-api", "DATABASE_URL", _devDb);
            ProjectVariables.Set(created, "acme-api", "staging", "DATABASE_URL", _stagingDb);
            ProjectVariables.Set(created, "acme-api", "staging", "STRIPE_KEY", "sk_staging_sentinel");
            created.AddEntry(new VaultEntry { GroupPath = "work", Title = "aws", Username = _awsUser, Password = "aws-password-sentinel" });
            created.AddEntry(new VaultEntry { GroupPath = ReservedGroups.Tokens, Title = "t1", Password = _tokenVerifier });
            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_stage_free_reference_given_no_stage_releases_nothing()
    {
        var resolved = Resolve("DATABASE_URL=kp://acme-api/DATABASE_URL\nOTHER=kp://acme-api/staging/STRIPE_KEY\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        Assert.Equal("DATABASE_URL", Assert.Single(resolved.Problems).Key);
        Assert.Contains("names no stage", resolved.Problems[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AllOrNothing_OneMissingKeyRefusesTheWhole()
    {
        var resolved = Resolve("DATABASE_URL=kp://acme-api/staging/DATABASE_URL\nMISSING=kp://acme-api/staging/NOT_THERE\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        var problem = Assert.Single(resolved.Problems);
        Assert.Equal("MISSING", problem.Key);
        Assert.Equal("(kp://acme-api/staging/NOT_THERE) NOT_THERE is not in this stage's set", problem.Reason);
        AssertNoValue(resolved);
    }

    [Fact]
    public void RenamedVariables_GetTheReferencedValues()
    {
        var resolved = Resolve("DB=kp://acme-api/staging/DATABASE_URL\nDEV_DB=kp://acme-api/dev/DATABASE_URL\nPROXY=http://proxy:3128\n");

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal(
            [new EnvVariable("DB", _stagingDb), new EnvVariable("DEV_DB", _devDb), new EnvVariable("PROXY", "http://proxy:3128")],
            resolved.Variables);
        Assert.Equal("acme-api", resolved.Project);
        Assert.Equal(EnvReferenceResolution.MixedProfile, resolved.Profile);
    }

    [Fact]
    public void EntryReference_ReleasesTheNamedField()
    {
        var resolved = Resolve("AWS_USER=kp:///work/aws#username\nAWS_PASSWORD=kp:///work/aws\n");

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal([new EnvVariable("AWS_USER", _awsUser), new EnvVariable("AWS_PASSWORD", "aws-password-sentinel")], resolved.Variables);
        Assert.Equal(EnvReferenceResolution.MixedProject, resolved.Project);
    }

    [Fact]
    public void ReservedGroupReference_IsRefused()
    {
        var resolved = Resolve($"T=kp:///{ReservedGroups.Tokens}/t1\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Contains("keeps for itself", Assert.Single(resolved.Problems).Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(_tokenVerifier, resolved.Refusal + string.Concat(resolved.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void ChangedOnDisk_Refuses()
    {
        using (var other = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(other, "acme-api", "staging", "DATABASE_URL", "elsewhere");
            other.Save();
        }

        var resolved = Resolve("DB=kp://acme-api/staging/DATABASE_URL\n");

        Assert.Equal(EnvOutcome.ChangedOnDisk, resolved.Outcome);
        Assert.Empty(resolved.Variables);
    }

    [Fact]
    public void EmptyField_Refuses()
    {
        var resolved = Resolve("AWS_URL=kp:///work/aws#url\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Equal("(kp:///work/aws#url) has an empty url", Assert.Single(resolved.Problems).Reason);
    }

    [Fact]
    public void An_unusable_key_the_file_never_names_refuses_nothing_as_on_the_session_path()
    {
        AddExpiredStagingKey();
        var document = Document("S=kp://acme-api/staging/STRIPE_KEY\n");

        var direct = EnvReferenceResolution.Resolve(_vault, document, _clock);
        var session = EnvReferenceResolution.Apply(document, EnvResolution.Resolve(_vault, "acme-api", "staging", ["STRIPE_KEY"], _clock));

        Assert.Equal([new EnvVariable("S", "sk_staging_sentinel")], direct.Variables);
        Assert.Equal(direct.Variables, session.Variables);
    }

    [Fact]
    public void An_unusable_referenced_key_refuses_the_file_on_its_own_line()
    {
        AddExpiredStagingKey();

        var resolved = Resolve("DB=kp://acme-api/staging/DATABASE_URL\nOLD=kp://acme-api/staging/OLD_KEY\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        var problem = Assert.Single(resolved.Problems);
        Assert.Equal("OLD", problem.Key);
        Assert.Contains("'acme-api/staging' cannot be used: OLD_KEY expired", problem.Reason, StringComparison.Ordinal);
        AssertNoValue(resolved);
    }

    [Fact]
    public void A_file_variable_a_reference_names_is_still_one_to_serve_as_a_file()
    {
        var released = EnvResolved.Released("acme-api", [new EnvVariable("DEPLOY_KEY", "a2V5") { IsFile = true }], "staging");

        var applied = EnvReferenceResolution.Apply(Document("KEY=kp://acme-api/staging/DEPLOY_KEY\n"), released);

        Assert.True(Assert.Single(applied.Variables).IsFile);
    }

    [Fact]
    public void Apply_maps_a_released_subset_onto_the_files_names_and_literals()
    {
        var document = Document("DB=kp://acme-api/staging/DATABASE_URL\nPROXY=http://proxy:3128\n");
        var released = EnvResolution.Resolve(_vault, "acme-api", "staging", ["DATABASE_URL"], _clock);

        var applied = EnvReferenceResolution.Apply(document, released);

        Assert.Equal([new EnvVariable("DB", _stagingDb), new EnvVariable("PROXY", "http://proxy:3128")], applied.Variables);
        Assert.Equal("staging", applied.Profile);

        var otherProfile = EnvResolution.Resolve(_vault, "acme-api", "dev", ["DATABASE_URL"], _clock);
        Assert.Equal(EnvOutcome.Unusable, EnvReferenceResolution.Apply(document, otherProfile).Outcome);
    }

    [Fact]
    public void A_reference_fills_in_its_own_items_placeholders_and_carries_each_text_filled_in_under_the_files_name()
    {
        ProjectVariables.Set(_vault, "acme-api", "staging", "API_URL", "https://{S:STRIPE_KEY}@api");
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "db", Username = "db-user", Password = "db-password-sentinel", Url = "postgres://{USERNAME}:{PASSWORD}@db" });
        _vault.Save();

        var resolved = Resolve("URL=kp://acme-api/staging/API_URL\nDB=kp:///work/db#url\nPROXY=http://{PASSWORD}@proxy\n");

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal(
            [
                new EnvVariable("URL", "https://sk_staging_sentinel@api"),
                new EnvVariable("DB", "postgres://db-user:db-password-sentinel@db"),
                new EnvVariable("PROXY", "http://{PASSWORD}@proxy"),
            ],
            resolved.Variables);
        Assert.Equal(
            [new EnvVariable("URL", "sk_staging_sentinel"), new EnvVariable("DB", "db-user"), new EnvVariable("DB", "db-password-sentinel")],
            resolved.Fills);

        var applied = EnvReferenceResolution.Apply(
            Document("URL=kp://acme-api/staging/API_URL\n"),
            EnvResolution.Resolve(_vault, "acme-api", "staging", ["API_URL"], _clock));

        Assert.Equal([new EnvVariable("URL", "https://sk_staging_sentinel@api")], applied.Variables);
        Assert.Equal([new EnvVariable("URL", "sk_staging_sentinel")], applied.Fills);
    }

    [Fact]
    public void An_entry_reference_keypaste_cannot_fill_in_refuses_the_file_naming_the_placeholder()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "db", Password = "db-password-sentinel", Url = "postgres://{S:DB_USER}:{PASSWORD}@db" });
        _vault.Save();

        var resolved = Resolve("DB=kp:///work/db#url\nAWS_USER=kp:///work/aws#username\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Equal(
            ("DB", "(kp:///work/db#url) holds the KeePass placeholder {S:…}, which names no field of its item"),
            (Assert.Single(resolved.Problems).Key, resolved.Problems[0].Reason));
        Assert.Empty(resolved.Variables);
        Assert.Empty(resolved.Fills);
        AssertNoValue(resolved);
        Assert.DoesNotContain("db-password-sentinel", resolved.Refusal, StringComparison.Ordinal);
    }

    /// <summary>Adds staging's <c>OLD_KEY</c> on an entry of its own that expired yesterday, and saves.</summary>
    private void AddExpiredStagingKey()
    {
        var old = new EntryName("services", "Old");
        _vault.AddEntry(new VaultEntry { GroupPath = old.GroupPath, Title = old.Title });
        Assert.True(_vault.SetFields(old, [new FieldWrite("OLD_KEY", "x")]));
        Assert.True(_vault.AddTag(old, "env:acme-api:staging"));
        _vault.SetExpiryUnchecked(old, _clock.GetUtcNow().AddDays(-1));
        _vault.Save();
    }

    [Fact]
    public void A_reference_with_an_id_resolves_by_it_with_no_warning_while_its_name_still_matches()
    {
        var id = StripeId();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal("sk_staging_sentinel", Assert.Single(resolved.Variables).Value);
        Assert.Empty(resolved.Warnings);
    }

    [Fact]
    public void A_reference_whose_variable_was_renamed_resolves_by_its_id_and_offers_the_reference_as_it_reads_now()
    {
        var id = StripeId();
        _vault.EditItem(ProjectVariables.Home("acme-api", "staging"), new ItemEdit { Fields = [new FieldEdit("STRIPE_KEY", "STRIPE_SECRET")] });
        _vault.Save();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal(new EnvVariable("STRIPE", "sk_staging_sentinel"), Assert.Single(resolved.Variables));
        var warning = Assert.Single(resolved.Warnings);
        Assert.Equal("STRIPE", warning.Name);
        Assert.Equal($"kp://acme-api/staging/STRIPE_KEY?id={id}", warning.Reference);
        Assert.Equal($"kp://acme-api/staging/STRIPE_SECRET?id={id}", warning.Rewrite);
        Assert.DoesNotContain("sk_staging_sentinel", warning.Reason + warning.Rewrite, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stage_free_reference_with_an_id_follows_the_rename_in_the_stage_chosen()
    {
        var id = StripeId();
        _vault.EditItem(ProjectVariables.Home("acme-api", "staging"), new ItemEdit { Fields = [new FieldEdit("STRIPE_KEY", "STRIPE_SECRET")] });
        _vault.Save();

        var document = EnvReferenceFile.WithStage(Document($"STRIPE=kp://acme-api/STRIPE_KEY?id={id}\n"), "acme-api", "staging");
        var resolved = EnvReferenceResolution.Resolve(_vault, document, _clock);

        Assert.Equal("sk_staging_sentinel", Assert.Single(resolved.Variables).Value);
        Assert.Equal($"kp://acme-api/staging/STRIPE_SECRET?id={id}", Assert.Single(resolved.Warnings).Rewrite);
    }

    [Fact]
    public void A_reference_whose_id_names_nothing_resolves_by_name_and_offers_the_id_its_record_gives_now()
    {
        var id = StripeId();

        var resolved = Resolve("STRIPE=kp://acme-api/staging/STRIPE_KEY?id=zzzzzzzz\n");

        Assert.Equal("sk_staging_sentinel", Assert.Single(resolved.Variables).Value);
        var warning = Assert.Single(resolved.Warnings);
        Assert.Contains("zzzzzzzz", warning.Reason, StringComparison.Ordinal);
        Assert.Equal($"kp://acme-api/staging/STRIPE_KEY?id={id}", warning.Rewrite);
    }

    [Fact]
    public void A_reference_without_an_id_resolves_by_name_with_no_warning()
    {
        StripeId();

        var resolved = Resolve("STRIPE=kp://acme-api/staging/STRIPE_KEY\n");

        Assert.Equal("sk_staging_sentinel", Assert.Single(resolved.Variables).Value);
        Assert.Empty(resolved.Warnings);
    }

    [Fact]
    public void A_reference_whose_id_names_another_projects_variable_is_refused_and_releases_nothing()
    {
        StripeId();
        ProjectVariables.Set(_vault, "billing", "staging", "BILLING_KEY", "billing-sentinel");
        var billing = Projects.ProjectRecords.Ensure(_vault, "billing").Record!.Variables.Single().Id;
        _vault.Save();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={billing}\nDB=kp://acme-api/staging/DATABASE_URL\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        var problem = Assert.Single(resolved.Problems);
        Assert.Equal("STRIPE", problem.Key);
        Assert.Contains("billing/BILLING_KEY, a variable of another project", problem.Reason, StringComparison.Ordinal);
        Assert.Equal("acme-api", resolved.Project);
        Assert.DoesNotContain("sentinel", problem.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_whose_variable_was_removed_is_refused_though_a_new_variable_has_its_name()
    {
        var id = StripeId();
        var staging = ProjectVariables.Home("acme-api", "staging");
        Assert.True(_vault.RemoveField(staging, "STRIPE_KEY"));
        ProjectVariables.Set(_vault, "acme-api", "staging", "STRIPE_KEY", "sk_new_sentinel");
        Projects.ProjectRecords.Ensure(_vault, "acme-api");
        _vault.Save();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        Assert.Contains("was removed", Assert.Single(resolved.Problems).Reason, StringComparison.Ordinal);
        Assert.Equal("sk_new_sentinel", Assert.Single(Resolve("STRIPE=kp://acme-api/staging/STRIPE_KEY\n").Variables).Value);
    }

    [Fact]
    public void A_reference_whose_variables_item_was_deleted_is_refused_rather_than_resolved_by_name()
    {
        var id = StripeId();
        var staging = ProjectVariables.Home("acme-api", "staging");
        _vault.RemoveEntry(staging, out _);
        ProjectVariables.Set(_vault, "acme-api", "staging", "STRIPE_KEY", "sk_other_sentinel");
        _vault.Save();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        Assert.Contains("whose item is no longer in this vault", Assert.Single(resolved.Problems).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_whose_variables_item_moved_to_another_project_is_refused()
    {
        var id = StripeId();
        var staging = ProjectVariables.Home("acme-api", "staging");
        var tags = _vault.Tags(staging)!;
        _vault.EditItem(staging, new ItemEdit { RemovedTags = tags, AddedTags = ["env:billing:staging"] });
        _vault.Save();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Contains("whose item is no longer in acme-api", Assert.Single(resolved.Problems).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_naming_the_projects_old_name_follows_its_id_after_a_rename_and_is_labelled_by_the_new_one()
    {
        var id = StripeId();
        Assert.True(Projects.ProjectRename.Preview(_vault, "acme-api", "acme-web").TryApply(_vault, out var renamed), renamed);
        _vault.Save();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal("sk_staging_sentinel", Assert.Single(resolved.Variables).Value);
        Assert.Equal("acme-web", resolved.Project);
        Assert.Equal("acme-web", resolved.Preview.Project);
        Assert.Equal($"kp://acme-web/staging/STRIPE_KEY?id={id}", Assert.Single(resolved.Warnings).Rewrite);
    }

    [Fact]
    public void A_reference_naming_a_projects_old_name_is_refused_once_another_project_uses_that_name()
    {
        var id = StripeId();
        Assert.True(Projects.ProjectRename.Preview(_vault, "acme-api", "acme-web").TryApply(_vault, out var renamed), renamed);
        ProjectVariables.Set(_vault, "acme-api", "staging", "STRIPE_KEY", "sk_reused_sentinel");
        _vault.Save();

        var resolved = Resolve($"STRIPE=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        var reason = Assert.Single(resolved.Problems).Reason;
        Assert.Contains("names a variable of acme-web, which was called acme-api before; acme-api is another project now", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("sentinel", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_whose_name_and_id_name_two_live_variables_is_refused_naming_both()
    {
        var id = StripeId();

        var resolved = Resolve($"PUBLIC=kp://acme-api/staging/DATABASE_URL?id={id}\n");

        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Empty(resolved.Variables);
        var problem = Assert.Single(resolved.Problems);
        Assert.Equal("PUBLIC", problem.Key);
        Assert.Contains("names acme-api/DATABASE_URL by name and acme-api/STRIPE_KEY by its ID", problem.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("sentinel", problem.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_followed_by_its_id_to_a_renamed_variable_names_that_variable_as_its_source()
    {
        var id = StripeId();
        _vault.EditItem(ProjectVariables.Home("acme-api", "staging"), new ItemEdit { Fields = [new FieldEdit("STRIPE_KEY", "STRIPE_SECRET")] });
        _vault.Save();

        var resolved = Resolve($"STRIPE_KEY=kp://acme-api/staging/STRIPE_KEY?id={id}\n");

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        var source = Assert.Single(resolved.Preview.Sources);
        Assert.Equal(("STRIPE_KEY", "STRIPE_SECRET"), (source.Key, source.Field));
        Assert.Equal(["STRIPE_SECRET (file says STRIPE_KEY)"], EnvReleasePrompt.For(resolved.Preview, ["deploy"], "/work").Keys);
    }

    /// <summary>Gives the project its record, saved, and answers the ID it gives the staging STRIPE_KEY.</summary>
    private string StripeId()
    {
        var record = Projects.ProjectRecords.Ensure(_vault, "acme-api").Record!;
        _vault.Save();
        return record.Variables.Single(variable => variable.Field == "STRIPE_KEY").Id;
    }

    private EnvResolved Resolve(string text) => EnvReferenceResolution.Resolve(_vault, Document(text), _clock);

    private static EnvReferenceDocument Document(string text)
    {
        Assert.True(EnvReferenceFile.TryParse(Encoding.UTF8.GetBytes(text), out var document));
        return document;
    }

    private static void AssertNoValue(EnvResolved resolved)
    {
        var said = resolved.Refusal + string.Concat(resolved.Problems.Select(problem => problem.Key + problem.Reason));

        foreach (var value in new[] { _devDb, _stagingDb, "sk_staging_sentinel", _awsUser, "aws-password-sentinel" })
        {
            Assert.DoesNotContain(value, said, StringComparison.Ordinal);
        }
    }
}
