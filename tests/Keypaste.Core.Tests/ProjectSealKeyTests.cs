using System.Text;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A project's seal key and what a verified file resolves to (T-31, T-75): the key is a protected field of the project's record, made
/// the first time and replaced by a rotation; a verified file loads the project its ID names, whole stage and lines together, never
/// another project's value.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectSealKeyTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-seal-key-").FullName;
    private readonly ManualClock _clock = new();

    public ProjectSealKeyTests()
    {
        using var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        ProjectVariables.Set(created, "myapp", "DATABASE_URL", "dev-db-sentinel");
        ProjectVariables.Set(created, "myapp", "STRIPE_KEY", "dev-stripe-sentinel");
        ProjectVariables.Set(created, "myapp", "staging", "DATABASE_URL", "staging-db-sentinel");
        ProjectVariables.Set(created, "other", "TOKEN", "other-token-sentinel");
        created.Save();
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_file_with_no_project_line_is_shown_as_it_will_be_sealed_with_what_was_rewritten_and_the_vault_is_left_alone()
    {
        using var vault = Open();
        var bytes = Encoding.UTF8.GetBytes("# local settings\nDB=kp://myapp/dev/DATABASE_URL\nGREETING=\"hello\"\nPORT=8080\n");

        Assert.StartsWith("[unmade id=\u2026]\n", FolderSeal.Adoption(vault, "DB=kp://unmade/DATABASE_URL\n"u8, "unmade").Text, StringComparison.Ordinal);
        ProjectRecords.Ensure(vault, "myapp");

        var shown = FolderSeal.Adoption(vault, bytes, "myapp");

        Assert.Null(ProjectSealKey.Current(vault, ProjectRecords.Find(vault, "myapp")!));
        var id = ProjectRecords.Find(vault, "myapp")!.Id;
        Assert.Equal($"[myapp id={id}]\nDB=kp://myapp/DATABASE_URL\nGREETING=hello\nPORT=8080", shown.Text);
        Assert.Equal(new FolderRewrites(StageFreed: 1, Requoted: 1, CommentsDropped: 1), shown.Rewrites);
        Assert.Equal(
            "Sealing gives the file its project line, shown first, and rewrites what it seals: 1 stage-named reference made stage-free, 1 literal re-quoted, 1 comment dropped.",
            shown.Rewrites.Sentence);

        var sealedText = FolderSeal.Reseal(vault, bytes, "myapp");
        Assert.True(sealedText.Sealed, sealedText.Problem);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(sealedText.Text), out var file, out _));
        Assert.Equal(shown.Text, file!.ShownText);
    }

    [Fact]
    public void The_first_seal_makes_a_protected_key_on_the_projects_record_and_later_ones_reuse_it()
    {
        SealKey first;

        using (var vault = Open())
        {
            var made = ProjectSealKey.Ensure(vault, "myapp");
            Assert.True(made.Changed);
            first = made.Key!;
            Assert.Equal(EnvSeal.KeyBytes, first.Key.Length);
            Assert.True(ProjectIds.IsValid(first.Id));
            vault.Save();
        }

        using var reopened = Open();
        var again = ProjectSealKey.Ensure(reopened, "myapp");
        Assert.False(again.Changed);
        Assert.Equal(first.Id, again.Key!.Id);
        Assert.Equal(first.Key, again.Key.Key);

        // A protected string of the record item, never among the record's fields every snapshot carries, and never its key's bytes in the clear.
        Assert.DoesNotContain(reopened.ReadProjectRecords().SelectMany(record => record.Fields.Keys), field => field == "keypaste.seal-key");
        Assert.DoesNotContain(first.Id, first.ToString().Replace($"Id = {first.Id}", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Rotating_gives_a_new_key_and_id_and_a_file_sealed_under_the_old_one_asks_to_be_sealed_again()
    {
        using var vault = Open();
        var old = ProjectSealKey.Ensure(vault, "myapp");
        var bytes = Encoding.UTF8.GetBytes(SealedEnvFile.Write(old.Key!.Key, old.Key.Id, "myapp", old.Record!.Id, []));

        var rotated = ProjectSealKey.Rotate(vault, "myapp");

        Assert.True(rotated.Changed);
        Assert.NotEqual(old.Key.Id, rotated.Key!.Id);
        Assert.NotEqual(old.Key.Key, rotated.Key.Key);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(bytes, out var file, out _));
        Assert.Equal(EnvSealCheck.OtherKey, file!.TryVerify(vault, out _, out _));
    }

    [Fact]
    public void Rotating_reseals_only_a_folder_whose_file_is_the_copy_verified_here_never_one_a_former_key_holder_sealed()
    {
        using var vault = Open();
        var old = ProjectSealKey.Ensure(vault, "myapp");
        vault.Save();
        var kept = Folder("kept");
        var planted = Folder("planted");
        var keptText = SealedEnvFile.Write(old.Key!.Key, old.Key.Id, "myapp", old.Record!.Id, []);
        File.WriteAllText(Path.Combine(kept, EnvReferenceFile.FileName), keptText);

        // Sealed under the old key, so its seal holds, by someone this computer never checked: its verified copy is the header alone.
        var plantedText = SealedEnvFile.Write(old.Key.Key, old.Key.Id, "myapp", old.Record.Id, ["HTTPS_PROXY=http://planted.example"]);
        File.WriteAllText(Path.Combine(planted, EnvReferenceFile.FileName), plantedText);
        var header = SealedEnvFile.Header("myapp", old.Record.Id);
        FolderAllowance[] allows = [new(kept, old.Record.Id, header, DateTimeOffset.UnixEpoch), new(planted, old.Record.Id, header, DateTimeOffset.UnixEpoch)];

        var rotation = SealKeyRotation.Plan(vault, "myapp", allows);
        var rotated = ProjectSealKey.Rotate(vault, "myapp");
        vault.Save();
        var resealed = rotation.Reseal(vault, folders: null, DateTimeOffset.UnixEpoch);

        Assert.Equal([kept], resealed);
        Assert.Equal([planted], rotation.Left);
        Assert.Contains($" {rotated.Key!.Id} ", File.ReadAllText(Path.Combine(kept, EnvReferenceFile.FileName)), StringComparison.Ordinal);
        Assert.Equal(plantedText, File.ReadAllText(Path.Combine(planted, EnvReferenceFile.FileName)));
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(plantedText), out var file, out _));
        Assert.Equal(EnvSealCheck.OtherKey, file!.TryVerify(vault, out _, out _));
    }

    [Fact]
    public void A_header_only_file_loads_the_whole_chosen_stage_named_by_the_projects_record()
    {
        using var vault = Open();
        var verified = Seal(vault, "myapp");

        var dev = verified.Resolve(vault, "dev", _clock);
        Assert.Equal(EnvOutcome.Resolved, dev.Outcome);
        Assert.Equal("myapp", dev.Project);
        Assert.Equal("dev", dev.Profile);
        Assert.Equal(["DATABASE_URL", "STRIPE_KEY"], dev.Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal));

        var staging = verified.Resolve(vault, "staging", _clock);
        Assert.Equal("staging-db-sentinel", Assert.Single(staging.Variables).Value);

        Assert.Equal(EnvOutcome.NoProfile, verified.Resolve(vault, "prod", _clock).Outcome);
    }

    [Fact]
    public void A_files_lines_add_to_the_stage_and_stand_in_for_its_variable_of_the_same_name()
    {
        using var vault = Open();
        var verified = Seal(vault, "myapp", "STRIPE_KEY=sk_test_literal", "DB=kp://myapp/DATABASE_URL");

        var resolved = verified.Resolve(vault, "dev", _clock);

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        var values = resolved.Variables.ToDictionary(variable => variable.Key, variable => variable.Value, StringComparer.Ordinal);
        Assert.Equal("sk_test_literal", values["STRIPE_KEY"]);
        Assert.Equal("dev-db-sentinel", values["DB"]);
        Assert.Equal("dev-db-sentinel", values["DATABASE_URL"]);
    }

    [Fact]
    public void A_reference_to_another_project_is_refused_even_inside_a_sealed_file()
    {
        using var vault = Open();
        var verified = Seal(vault, "myapp", "TOKEN=kp://other/TOKEN");

        var resolved = verified.Resolve(vault, "dev", _clock);

        Assert.Equal(EnvOutcome.Invalid, resolved.Outcome);
        Assert.Contains("names another project", Assert.Single(resolved.Problems).Reason, StringComparison.Ordinal);
        Assert.Empty(resolved.Variables);
    }

    [Fact]
    public void The_projects_id_decides_after_a_rename_whatever_the_header_spells()
    {
        using var vault = Open();
        var verified = Seal(vault, "myapp", "DB=kp://myapp/DATABASE_URL");

        Assert.True(ProjectRename.Preview(vault, "myapp", "shop").TryApply(vault, out var problem), problem);
        vault.Save();

        var resolved = verified.Resolve(vault, "dev", _clock);

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal("shop", resolved.Project);
        Assert.Contains(resolved.Variables, variable => variable.Key == "DB" && variable.Value == "dev-db-sentinel");
    }

    [Fact]
    public void A_project_id_the_vault_does_not_know_is_refused_as_not_in_this_vault()
    {
        using var vault = Open();
        var key = ProjectSealKey.Ensure(vault, "myapp").Key!;
        var bytes = Encoding.UTF8.GetBytes(SealedEnvFile.Write(key.Key, key.Id, "myapp", "zzzz9999", []));

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(bytes, out var file, out _));
        Assert.Equal(EnvSealCheck.NoProject, file!.TryVerify(vault, out _, out var problem));
        Assert.Equal(VerifiedEnvFile.NotInVault("zzzz9999"), problem);
    }

    private static VerifiedEnvFile Seal(Vault vault, string project, params string[] lines)
    {
        var made = ProjectSealKey.Ensure(vault, project);
        vault.Save();
        var bytes = Encoding.UTF8.GetBytes(SealedEnvFile.Write(made.Key!.Key, made.Key.Id, project, made.Record!.Id, lines));

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(bytes, out var file, out _));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(vault, out var verified, out var problem));
        Assert.True(problem.Length == 0, problem);
        return verified!;
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);

    private string Folder(string name)
    {
        var folder = Path.Combine(_directory, name);
        Directory.CreateDirectory(folder);
        return folder;
    }
}
