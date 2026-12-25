using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// An environment brings in a <c>.env</c> chosen from anywhere: read and checked whole, previewed by name, then moved into
/// keypaste or imported with the file kept as it was, to the keys <c>keypaste run</c> reads.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EnvImportThroughAppTests : IDisposable
{
    private const string _apiKey = "sk_live_e1b_api_4d9a";
    private const string _dbUrl = "postgres://e1b:db_71c2@localhost/app";
    private const string _imported = "imported_e1b_value_b83f";

    private readonly TempVault _fixture = new();
    private readonly string _project = Directory.CreateTempSubdirectory("keypaste-e1b-project-").FullName;
    private readonly FakeVaultFilePicker _picker = new();
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));

    public EnvImportThroughAppTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "dev", "API_KEY", _apiKey);
            ProjectVariables.Set(vault, "dev", "DB_URL", _dbUrl);
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _countdown.Dispose();
        _fixture.Dispose();
        Directory.Delete(_project, recursive: true);
    }

    [Fact]
    public async Task Import_and_keep_the_file_stores_exactly_its_keys_leaves_the_file_as_it_was_and_shows_no_value()
    {
        var file = Path.Combine(_project, "local.env");
        File.WriteAllText(file, $"API_KEY={_apiKey}\nFRESH={_imported}\nDB_URL=replaced_{_dbUrl}\n");
        var before = File.ReadAllBytes(file);
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var folder = screen.OpenProject!.Folder;

        await folder.ChooseFileCommand.PressAsync();

        Assert.True(folder.IsReviewingMove);
        Assert.Equal("Import local.env", folder.ReviewTitle);
        Assert.Equal("dev", folder.ReviewStage);
        Assert.Equal([("API_KEY", "unchanged"), ("FRESH", "new"), ("DB_URL", "replaces the current value")], folder.MoveRows.Select(row => (row.Key, row.Change)));
        Assert.DoesNotContain(folder.MoveRows, row => row.Key.Contains(_imported, StringComparison.Ordinal) || row.Change.Contains(_apiKey, StringComparison.Ordinal));
        Assert.True(folder.ImportKeepCommand.CanExecute(null));
        Assert.True(folder.ConfirmMoveCommand.CanExecute(null));

        folder.ImportKeepCommand.Press();

        Assert.False(folder.IsReviewingMove);
        Assert.Null(screen.Error);
        Assert.Equal("Imported local.env. The file is as it was.", screen.Notice);
        Assert.Equal(3, screen.OpenProject.Variables.Count);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(File.Exists(Path.Combine(_project, ".env.keypaste")));

        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(
            [new EnvVariable("API_KEY", _apiKey), new EnvVariable("DB_URL", "replaced_" + _dbUrl), new EnvVariable("FRESH", _imported)],
            EnvResolution.List(reread, "dev", "dev").Variables);
    }

    [Fact]
    public async Task Import_and_convert_to_references_replaces_the_file_with_references()
    {
        var file = Path.Combine(_project, "local.env");
        File.WriteAllText(file, $"FRESH={_imported}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var folder = screen.OpenProject!.Folder;

        await folder.ChooseFileCommand.PressAsync();
        folder.ConfirmMoveCommand.Press();

        Assert.Null(screen.Error);
        Assert.False(File.Exists(file));
        // The sealed file names the project and loads its stage at run time; it holds no reference or value of its own.
        var lines = File.ReadAllLines(Path.Combine(_project, ".env.keypaste"));
        Assert.Equal($"[dev id={Core.Projects.ProjectRecords.Find(_session.Unlocked!, "dev")!.Id}]", lines[0]);
        Assert.StartsWith("# keypaste-seal: 1 ", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dotenv_with_a_problem_brings_in_nothing_and_names_the_line_not_the_text()
    {
        var file = Path.Combine(_project, ".env");
        File.WriteAllText(file, $"FRESH={_imported}\nBROKEN=\"{_imported}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var folder = screen.OpenProject!.Folder;
        await folder.ChooseFileCommand.PressAsync();

        Assert.Contains("Nothing was brought in", folder.MoveRefusal, StringComparison.Ordinal);
        Assert.Contains("line 2", folder.MoveRefusal, StringComparison.Ordinal);
        Assert.DoesNotContain(_imported, folder.MoveRefusal, StringComparison.Ordinal);
        Assert.False(folder.ImportKeepCommand.CanExecute(null));
        Assert.False(folder.ConfirmMoveCommand.CanExecute(null));

        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.DoesNotContain(EnvResolution.List(reread, "dev", "dev").Variables, variable => variable.Key == "FRESH");
    }

    [Fact]
    public async Task A_reviewed_file_writes_nothing_until_a_choice_is_made()
    {
        var file = Path.Combine(_project, ".env");
        File.WriteAllText(file, $"FRESH={_imported}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var folder = screen.OpenProject!.Folder;

        await folder.ChooseFileCommand.PressAsync();
        Assert.True(folder.IsReviewingMove);
        folder.CancelMoveCommand.Press();

        Assert.False(folder.IsReviewingMove);
        Assert.True(File.Exists(file));
        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(["API_KEY", "DB_URL"], EnvResolution.List(reread, "dev", "dev").Variables.Select(variable => variable.Key));
    }

    private EnvSetsViewModel Screen() => new(_session, _countdown, _picker);
}
