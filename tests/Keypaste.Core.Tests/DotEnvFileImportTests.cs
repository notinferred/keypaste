using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Importing a <c>.env</c> into a stage checks everything before writing, writes all of it or nothing, and leaves the file as it is.</summary>
[Trait("Level", "Process")]
public sealed class DotEnvFileImportTests : IDisposable
{
    private const string _dotenv = "DATABASE_URL=postgres://db-secret\nAPI_KEY=api-secret\n";
    private static readonly EntryName _home = ProjectVariables.Home("acme");

    private readonly GitFolder _folder = new();
    private readonly string _vaults = Directory.CreateTempSubdirectory("keypaste-import-").FullName;
    private readonly Vault _vault;

    public DotEnvFileImportTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_vaults, "vault.kdbx"), EnvStoreTests.MasterPassword);
    }

    public void Dispose()
    {
        _vault.Dispose();
        _folder.Dispose();
        Directory.Delete(_vaults, recursive: true);
    }

    /// <summary>A .env from anywhere, whatever its name, imports into the stage; it and a .env.keypaste beside it stay exactly as they were.</summary>
    [Theory]
    [InlineData(".env")]
    [InlineData("prod.env")]
    public void The_values_are_imported_and_every_file_is_kept_byte_for_byte(string name)
    {
        var file = _folder.File_(name);
        File.WriteAllText(file, _dotenv);
        File.WriteAllText(_folder.File_(".env.keypaste"), "# an earlier version's\n");
        ProjectVariables.Set(_vault, "acme", "API_KEY", "old-key");
        var before = File.ReadAllBytes(file);

        var import = Prepare(name);

        Assert.Null(import.Refusal);
        Assert.Equal(file, import.FilePath);
        Assert.Equal(
            [("DATABASE_URL", EnvPasteChange.New), ("API_KEY", EnvPasteChange.Replaces)],
            import.Rows.Select(row => (row.Key, row.Change)));

        Assert.Null(import.Import(Writer));
        Assert.Equal("postgres://db-secret", Read("DATABASE_URL"));
        Assert.Equal("api-secret", _vault.ReadField(_home, "API_KEY"));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal("# an earlier version's\n", File.ReadAllText(_folder.File_(".env.keypaste")));
        Assert.False(File.Exists(_folder.File_(".gitignore")));
        Assert.Equal(SavedRead.Current, _vault.ReadSaved(out _));
    }

    /// <summary>A line whose chosen type its value doesn't fit stops the import, and choosing again brings it back without reading the file again.</summary>
    [Fact]
    public void A_line_left_out_is_not_imported_and_a_type_its_value_does_not_fit_stops_everything()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        ProjectVariables.Set(_vault, "acme", "API_KEY", "old-key");
        var import = Prepare();

        import.Choose(_vault, new() { Types = new Dictionary<string, FieldType>(StringComparer.Ordinal) { ["API_KEY"] = FieldType.Date } });
        Assert.Equal([EnvPasteChange.New, EnvPasteChange.Refused], import.Rows.Select(row => row.Change));
        Assert.NotNull(import.Refusal);
        Assert.Equal(import.Refusal, import.Import(Writer));
        Assert.Null(Read("DATABASE_URL"));

        import.Choose(_vault, new() { LeftOut = new HashSet<string>(StringComparer.Ordinal) { "API_KEY", "DATABASE_URL" } });
        Assert.True(import.LeavesEverythingOut);

        import.Choose(_vault, new() { LeftOut = new HashSet<string>(StringComparer.Ordinal) { "API_KEY" } });
        Assert.Null(import.Refusal);
        Assert.False(import.LeavesEverythingOut);

        Assert.Null(import.Import(Writer));
        Assert.Equal("postgres://db-secret", Read("DATABASE_URL"));
        Assert.Equal("old-key", _vault.ReadField(_home, "API_KEY"));
    }

    [Fact]
    public void Git_is_asked_whether_it_tracks_the_file()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        Assert.Equal((false, false), (Prepare().IsTracked, Prepare().IsGitUnchecked));

        Assert.True(_folder.Git("add", ".env").Succeeded);

        Assert.True(Prepare().IsTracked);
        Assert.True(Prepare(git: new GitIgnoreTests.MissingGit()).IsGitUnchecked);
    }

    [Theory]
    [InlineData(null, "there is no file")]
    [InlineData("A=1\nB=\"unclosed-secret\n", "line 2")]
    [InlineData("A=kp://acme/dev/A\n", "kp:// reference")]
    [InlineData("GOOD=1\nkpxc_note=2\n", "kpxc_note")]
    public void A_file_that_cannot_be_imported_is_refused_and_writes_nothing(string? contents, string reason)
    {
        if (contents is not null)
        {
            File.WriteAllText(_folder.File_(".env"), contents);
        }

        var import = Prepare();

        Assert.Contains(reason, import.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", import.Refusal, StringComparison.Ordinal);
        Assert.NotNull(import.Import(Writer));
        Assert.Null(_vault.Find(_home));
    }

    [Fact]
    public void A_file_changed_after_it_was_read_writes_nothing()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        var import = Prepare();
        File.AppendAllText(_folder.File_(".env"), "ADDED=later\n");

        Assert.Contains("changed after keypaste read it", import.Import(Writer), StringComparison.Ordinal);
        Assert.Null(Read("DATABASE_URL"));
    }

    [Fact]
    public void A_vault_that_cannot_be_saved_says_why()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);

        Assert.Equal("the vault is locked", Prepare().Import(_ => "the vault is locked"));
        Assert.Null(Read("DATABASE_URL"));
    }

    [Fact]
    public void A_stage_changed_since_the_review_writes_nothing()
    {
        File.WriteAllText(_folder.File_(".env"), _dotenv);
        var import = Prepare();
        ProjectVariables.Set(_vault, "acme", "API_KEY", "api-secret");
        _vault.Save();

        Assert.Contains("changed since this was shown", import.Import(Writer), StringComparison.Ordinal);
        Assert.Null(Read("DATABASE_URL"));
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

    [Fact]
    public void A_review_closed_before_its_edit_starts_writes_nothing()
    {
        File.WriteAllText(_folder.File_(".env"), "PORT=8000\n");
        var import = Prepare();

        var problem = import.Import(edit =>
        {
            import.Forget();
            return Writer(edit);
        });

        Assert.Contains("was closed", problem, StringComparison.Ordinal);
        Assert.Null(Read("PORT"));
    }

    [Fact]
    public void A_review_closed_during_its_edit_still_finishes_it()
    {
        File.WriteAllText(_folder.File_(".env"), "PORT=8000\n");
        var import = Prepare();
        _vault.Edited += (_, _) => import.Forget();

        Assert.Null(import.Import(Writer));
        Assert.Equal("8000", Read("PORT"));
    }

    private DotEnvFileImport Prepare(string name = ".env", Keypaste.Core.Processes.IProcessRunner? git = null) =>
        DotEnvFileImport.Prepare(_vault, _folder.File_(name), "acme", "dev", git ?? GitFolder.Runner);

    private string? Read(string key) => _vault.ReadField(EnvStore.VariableItem("acme", key), key);

    private string? Writer(Func<Vault, bool> edit)
    {
        if (edit(_vault))
        {
            _vault.Save();
        }

        return null;
    }
}
