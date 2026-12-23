using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Moving a folder's <c>.env</c> into keypaste checks everything before writing, then runs its steps in order and stops at
/// the first failure, each step whole or not at all; <c>.env</c> goes last, only while it holds what was read, so no failure
/// loses a value.
/// </summary>
[Trait("Level", "Process")]
public sealed class FolderAdoptionTests : IDisposable
{
    private const string _dotenv = "DATABASE_URL=postgres://db-secret\nAPI_KEY=api-secret\n";
    private static readonly EntryName _home = ProjectVariables.Home("acme");

    private readonly GitFolder _folder = new();
    private readonly string _vaults = Directory.CreateTempSubdirectory("keypaste-adoption-").FullName;
    private readonly Vault _vault;

    public FolderAdoptionTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_vaults, "vault.kdbx"), EnvStoreTests.MasterPassword);
    }

    public void Dispose()
    {
        _vault.Dispose();
        _folder.Dispose();
        Directory.Delete(_vaults, recursive: true);
    }

    /// <summary>The file a move writes: the project's header and its seal under the key the move's save kept, loading the whole stage.</summary>
    private string WrittenReferences()
    {
        var record = ProjectRecords.Find(_vault, "acme")!;
        var key = ProjectSealKey.Current(_vault, record)!;
        return SealedEnvFile.Write(key.Key, key.Id, "acme", record.Id, []);
    }

    [Fact]
    public void Every_step_runs_in_a_git_work_tree_and_the_folder_ends_with_references_only()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        ProjectVariables.Set(_vault, "acme", "API_KEY", "old-key");

        var adoption = Prepare();

        Assert.Null(adoption.Refusal);
        Assert.Equal(
            [("DATABASE_URL", EnvPasteChange.New), ("API_KEY", EnvPasteChange.Replaces)],
            adoption.Rows.Select(row => (row.Key, row.Change)));
        Assert.True(adoption.WritesReferenceFile);
        Assert.Equal(FolderAdoptionWarnings.None, adoption.Warnings);
        Assert.NotNull(adoption.Repository);

        var result = adoption.Apply(Writer, deleteDotEnv: true);

        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal(
            [FolderAdoptionStep.Vault, FolderAdoptionStep.ReferenceFile, FolderAdoptionStep.GitIgnore, FolderAdoptionStep.DeleteDotEnv],
            result.Done);
        Assert.Equal(SourceCleanup.Deleted, result.Cleanup);
        Assert.False(File.Exists(_folder.File_(".env")));
        Assert.Equal(WrittenReferences(), File.ReadAllText(_folder.File_(".env.keypaste")));
        Assert.Equal("/.env\n", File.ReadAllText(_folder.File_(".gitignore")));
        Assert.Equal("postgres://db-secret", _vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"), StringComparer.Ordinal);
        Assert.Equal("api-secret", _vault.ReadField(_home, "API_KEY"), StringComparer.Ordinal);
        Assert.Equal(SavedRead.Current, _vault.ReadSaved(out _));
    }

    /// <summary>
    /// A line left out would be lost with the file, so the move is refused and the file can only be imported and kept; a line whose chosen type its
    /// value doesn't fit stays in the review and stops both, and choosing again brings both back without reading the file again.
    /// </summary>
    [Fact]
    public void A_line_left_out_never_moves_and_a_type_its_value_does_not_fit_stops_everything()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        ProjectVariables.Set(_vault, "acme", "API_KEY", "old-key");
        var adoption = Prepare();

        adoption.Choose(_vault, new() { Types = new Dictionary<string, FieldType>(StringComparer.Ordinal) { ["API_KEY"] = FieldType.Date } });
        Assert.Equal([EnvPasteChange.New, EnvPasteChange.Refused], adoption.Rows.Select(row => row.Change));
        Assert.NotNull(adoption.ImportRefusal);
        Assert.Empty(adoption.ImportOnly(Writer).Done);
        AssertNothingWritten(_dotenv);

        adoption.Choose(_vault, new() { LeftOut = new HashSet<string>(StringComparer.Ordinal) { "API_KEY", "DATABASE_URL" } });
        Assert.True(adoption.LeavesEverythingOut);

        adoption.Choose(_vault, new() { LeftOut = new HashSet<string>(StringComparer.Ordinal) { "API_KEY" } });
        Assert.Null(adoption.ImportRefusal);
        Assert.False(adoption.LeavesEverythingOut);
        Assert.Contains("holds lines you left out", adoption.Refusal, StringComparison.Ordinal);
        Assert.Empty(adoption.Apply(Writer, deleteDotEnv: true).Done);
        AssertNothingWritten(_dotenv);

        var kept = adoption.ImportOnly(Writer);

        Assert.True(kept.Succeeded, kept.Problem);
        Assert.Equal("postgres://db-secret", _vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"), StringComparer.Ordinal);
        Assert.Equal("old-key", _vault.ReadField(_home, "API_KEY"), StringComparer.Ordinal);
        Assert.Equal(_dotenv, File.ReadAllText(_folder.File_(".env")));
        Assert.False(File.Exists(_folder.File_(".env.keypaste")));
    }

    [Fact]
    public void The_review_counts_the_comment_lines_a_deleted_file_loses()
    {
        File.WriteAllText(_folder.File_(".env"), "# one\nA=1\n# B=2\n");
        var adoption = Prepare();

        Assert.Equal(2, adoption.CommentLines);
        adoption.Choose(_vault, new() { LeftOut = new HashSet<string>(StringComparer.Ordinal) { "A" } });
        Assert.Equal(2, adoption.CommentLines);
    }

    [Fact]
    public void Outside_git_there_is_no_gitignore_step_and_dotenv_is_kept_unless_asked()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);

        var result = Prepare().Apply(Writer, deleteDotEnv: false);

        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal([FolderAdoptionStep.Vault, FolderAdoptionStep.ReferenceFile], result.Done);
        Assert.Null(result.Cleanup);
        Assert.Equal(_dotenv, File.ReadAllText(_folder.File_(".env")));
        Assert.False(File.Exists(_folder.File_(".gitignore")));
    }

    [Fact]
    public void Git_warns_of_a_tracked_dotenv_and_never_of_an_ignored_sealed_file()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        File.WriteAllText(_folder.File_(".gitignore"), ".env.*\n");
        Assert.True(_folder.Git("add", ".env").Succeeded);

        // T-64: a sealed file works whether git tracks it or ignores it.
        Assert.Equal(FolderAdoptionWarnings.DotEnvTracked, Prepare().Warnings);
        Assert.Equal(FolderAdoptionWarnings.GitUnchecked, Prepare(new GitIgnoreTests.MissingGit()).Warnings);
    }

    [Fact]
    public void The_projects_own_sealed_file_already_there_is_kept_and_not_written()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        ProjectVariables.Set(_vault, "acme", "DATABASE_URL", "postgres://db-secret");
        var made = FolderSeal.New(_vault, "acme");
        _vault.Save();
        File.WriteAllText(_folder.File_(".env.keypaste"), made.Text);

        var adoption = Prepare();
        Assert.False(adoption.WritesReferenceFile);
        var result = adoption.Apply(Writer, deleteDotEnv: true);
        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal(made.Text, File.ReadAllText(_folder.File_(".env.keypaste")));
    }

    [Theory]
    [InlineData("no-dotenv", "there is no .env")]
    [InlineData("unreadable", "line 2")]
    [InlineData("reference", "kp:// reference")]
    [InlineData("refused-name", "kpxc_note")]
    [InlineData("other-references", "keypaste never writes over it")]
    public void Prepare_refuses_and_writes_nothing(string situation, string reason)
    {
        switch (situation)
        {
            case "unreadable":
                File.WriteAllText(_folder.File_(".env"), "A=1\nB=\"unclosed-secret\n");
                break;
            case "reference":
                File.WriteAllText(_folder.File_(".env"), "A=kp://acme/dev/A\n");
                break;
            case "refused-name":
                File.WriteAllText(_folder.File_(".env"), "GOOD=1\nkpxc_note=2\n");
                break;
            case "other-references":
                File.WriteAllText(_folder.File_(".env"), _dotenv);
                File.WriteAllText(_folder.File_(".env.keypaste"), "# mine\n");
                break;
        }

        var before = Directory.GetFiles(_folder.Path_).Select(File.ReadAllText).ToList();
        var adoption = Prepare();

        Assert.Contains(reason, adoption.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", adoption.Refusal, StringComparison.Ordinal);
        Assert.False(adoption.Apply(Writer, deleteDotEnv: true).Succeeded);
        Assert.Equal(before, Directory.GetFiles(_folder.Path_).Select(File.ReadAllText).ToList());
        Assert.Null(_vault.Find(_home));
    }

    [Fact]
    public void A_dotenv_changed_after_it_was_read_stops_before_the_vault_and_writes_nothing()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        var adoption = Prepare();
        File.AppendAllText(_folder.File_(".env"), "ADDED=later\n");

        var result = adoption.Apply(Writer, deleteDotEnv: true);

        Assert.Equal((FolderAdoptionStep.Vault, 0), (result.Failed, result.Done.Count));
        Assert.Contains("changed after keypaste read it", result.Problem, StringComparison.Ordinal);
        AssertNothingWritten(_dotenv + "ADDED=later\n");
    }

    [Fact]
    public void A_vault_that_cannot_be_saved_stops_there_and_the_folder_is_untouched()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);

        var result = Prepare().Apply(_ => "the vault is locked", deleteDotEnv: true);

        Assert.Equal((FolderAdoptionStep.Vault, "the vault is locked"), (result.Failed, result.Problem));
        Assert.Empty(result.Done);
        AssertNothingWritten(_dotenv);
    }

    [Fact]
    public void A_stage_changed_since_the_preview_stops_at_the_vault_and_saves_nothing()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        var adoption = Prepare();
        ProjectVariables.Set(_vault, "acme", "API_KEY", "api-secret");
        _vault.Save();

        var result = adoption.Apply(Writer, deleteDotEnv: true);

        Assert.Equal(FolderAdoptionStep.Vault, result.Failed);
        Assert.Contains("changed since this was shown", result.Problem, StringComparison.Ordinal);
        Assert.Null(_vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"));
        AssertNothingWritten(_dotenv);
    }

    [Fact]
    public void A_reference_file_that_appears_meanwhile_is_never_written_over_and_dotenv_is_kept()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        var adoption = Prepare();
        File.WriteAllText(_folder.File_(".env.keypaste"), "# someone else's\n");

        var result = adoption.Apply(Writer, deleteDotEnv: true);

        Assert.Equal(FolderAdoptionStep.ReferenceFile, result.Failed);
        Assert.Equal([FolderAdoptionStep.Vault], result.Done);
        Assert.Equal("# someone else's\n", File.ReadAllText(_folder.File_(".env.keypaste")));
        Assert.Equal(_dotenv, File.ReadAllText(_folder.File_(".env")));
        Assert.False(File.Exists(_folder.File_(".gitignore")));
    }

    [Fact]
    public void A_gitignore_that_cannot_be_written_stops_there_and_dotenv_is_kept()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        var adoption = Prepare();
        Directory.CreateDirectory(_folder.File_(".gitignore"));

        var result = adoption.Apply(Writer, deleteDotEnv: true);

        Assert.Equal(FolderAdoptionStep.GitIgnore, result.Failed);
        Assert.Equal([FolderAdoptionStep.Vault, FolderAdoptionStep.ReferenceFile], result.Done);
        Assert.Equal(_dotenv, File.ReadAllText(_folder.File_(".env")));
    }

    /// <summary>A save landing while the vault is written: the values read are in keypaste, and what was saved since is kept.</summary>
    [Fact]
    public void A_dotenv_changed_during_the_move_is_kept_with_what_was_saved_into_it()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);

        var result = Prepare().Apply(
            edit =>
            {
                File.AppendAllText(_folder.File_(".env"), "SAVED=meanwhile\n");
                return Writer(edit);
            },
            deleteDotEnv: true);

        Assert.Equal((FolderAdoptionStep.DeleteDotEnv, SourceCleanup.Changed), (result.Failed, result.Cleanup));
        Assert.Equal([FolderAdoptionStep.Vault, FolderAdoptionStep.ReferenceFile, FolderAdoptionStep.GitIgnore], result.Done);
        Assert.Equal(_dotenv + "SAVED=meanwhile\n", File.ReadAllText(_folder.File_(".env")));
        Assert.Equal("api-secret", _vault.ReadField(EnvStore.VariableItem("acme", "API_KEY"), "API_KEY"), StringComparer.Ordinal);
    }

    [Fact]
    public void Each_line_carries_what_the_reader_changed_in_its_value()
    {
        File.WriteAllText(_folder.File_(".env"), "CUT=kept #lost\nCALLBACK=${HOST}/back\nBOTH=${HOST} #lost\nPLAIN=value\nQUOTED=\"a #b\"\n");

        var rows = Prepare().Rows.ToDictionary(row => row.Key, row => row.Notes);

        Assert.Equal([DotEnvNoteKind.InlineCommentRemoved], rows["CUT"]);
        Assert.Equal([DotEnvNoteKind.LiteralInterpolation], rows["CALLBACK"]);
        Assert.Equal([DotEnvNoteKind.InlineCommentRemoved, DotEnvNoteKind.LiteralInterpolation], rows["BOTH"].Order());
        Assert.Empty(rows["PLAIN"]);
        Assert.Empty(rows["QUOTED"]);
    }

    /// <summary>A .env from anywhere, whatever its name, imports into the stage and stays exactly as it was when kept.</summary>
    [Fact]
    public void A_file_from_anywhere_imports_and_is_kept_byte_for_byte()
    {
        var file = _folder.File_("prod.env");
        File.WriteAllText(file, _dotenv);
        File.WriteAllText(_folder.File_(".env.keypaste"), "# someone else's\n");
        var before = File.ReadAllBytes(file);

        var adoption = FolderAdoption.PrepareFile(_vault, file, "acme", "dev", GitFolder.Runner);

        Assert.Contains("keypaste never writes over it", adoption.Refusal, StringComparison.Ordinal);
        Assert.Null(adoption.ImportRefusal);
        Assert.Equal(file, adoption.DotEnvPath);
        Assert.False(adoption.Apply(Writer, deleteDotEnv: true).Succeeded);

        var result = adoption.ImportOnly(Writer);

        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal([FolderAdoptionStep.Vault], result.Done);
        Assert.Equal("api-secret", _vault.ReadField(EnvStore.VariableItem("acme", "API_KEY"), "API_KEY"));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal("# someone else's\n", File.ReadAllText(_folder.File_(".env.keypaste")));
    }

    /// <summary>Moving a file named otherwise writes .env.keypaste beside it and ignores the file by its own name.</summary>
    [Fact]
    public void Moving_a_file_named_otherwise_writes_references_beside_it_and_ignores_it_by_name()
    {
        _folder.Init();
        var file = _folder.File_("local.env");
        File.WriteAllText(file, _dotenv);

        var result = FolderAdoption.PrepareFile(_vault, file, "acme", "dev", GitFolder.Runner).Apply(Writer, deleteDotEnv: true);

        Assert.True(result.Succeeded, result.Problem);
        Assert.False(File.Exists(file));
        Assert.Equal(WrittenReferences(), File.ReadAllText(_folder.File_(".env.keypaste")));
        Assert.Equal("/local.env\n", File.ReadAllText(_folder.File_(".gitignore")));
    }

    [Fact]
    public void Retiring_a_review_before_its_edit_starts_keeps_the_source_and_writes_nothing()
    {
        const string contents = "# original\r\nPORT=8000\r\n";
        var path = _folder.File_(".env");
        File.WriteAllText(path, contents);
        var before = File.ReadAllBytes(path);
        var adopted = Prepare();

        var result = adopted.Apply(edit =>
        {
            adopted.Forget();
            return Writer(edit);
        }, deleteDotEnv: true);

        Assert.False(result.Succeeded);
        Assert.Empty(result.Done);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(adopted.ReferencePath));
        Assert.Null(_vault.ReadField(EnvStore.VariableItem("acme", "PORT"), "PORT"));
    }

    [Fact]
    public void A_review_retired_during_its_edit_still_finishes_what_was_agreed()
    {
        var path = _folder.File_(".env");
        File.WriteAllText(path, "PORT=8000\n");
        var adopted = Prepare();
        var retired = false;
        _vault.Edited += (_, _) =>
        {
            retired = true;
            adopted.Forget();
        };

        var result = adopted.Apply(Writer, deleteDotEnv: true);

        Assert.True(result.Succeeded, result.Problem);
        Assert.True(retired);
        Assert.False(File.Exists(path));
        Assert.Equal("8000", _vault.ReadField(EnvStore.VariableItem("acme", "PORT"), "PORT"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_changed_or_missing_reference_keeps_the_source_even_after_the_vault_step(bool changed, bool late)
    {
        var path = _folder.File_(".env");
        var reference = _folder.File_(EnvReferenceFile.FileName);
        File.WriteAllText(path, "PORT=8000\n");
        ProjectVariables.Set(_vault, "acme", "HOST", "localhost");
        var made = FolderSeal.New(_vault, "acme");
        _vault.Save();
        File.WriteAllText(reference, made.Text);
        var adopted = Prepare();
        Assert.False(adopted.WritesReferenceFile);
        Assert.Null(adopted.Refusal);

        if (!late)
        {
            ChangeReference();
        }

        var result = adopted.Apply(edit =>
        {
            var problem = Writer(edit);
            if (late)
            {
                ChangeReference();
            }

            return problem;
        }, deleteDotEnv: true);

        Assert.False(result.Succeeded);
        Assert.Equal(late ? FolderAdoptionStep.ReferenceFile : FolderAdoptionStep.Vault, result.Failed);
        Assert.Contains(EnvReferenceFile.FileName, result.Problem, StringComparison.Ordinal);
        Assert.Equal("PORT=8000\n", File.ReadAllText(path));
        Assert.Equal(changed ? "# changed\n" : null, File.Exists(reference) ? File.ReadAllText(reference) : null);
        Assert.Equal(late ? "8000" : null, _vault.ReadField(EnvStore.VariableItem("acme", "PORT"), "PORT"));

        void ChangeReference()
        {
            if (changed)
            {
                File.WriteAllText(reference, "# changed\n");
            }
            else
            {
                File.Delete(reference);
            }
        }
    }

    private FolderAdoption Prepare(Keypaste.Core.Processes.IProcessRunner? git = null) =>
        FolderAdoption.Prepare(_vault, _folder.Path_, "acme", "dev", git ?? GitFolder.Runner);

    private string? Writer(Func<Vault, bool> edit)
    {
        if (edit(_vault))
        {
            _vault.Save();
        }

        return null;
    }

    private void AssertNothingWritten(string dotenv)
    {
        Assert.Equal(dotenv, File.ReadAllText(_folder.File_(".env")));
        Assert.False(File.Exists(_folder.File_(".env.keypaste")));
        Assert.False(File.Exists(_folder.File_(".gitignore")));
        Assert.Null(_vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"));
    }
}
