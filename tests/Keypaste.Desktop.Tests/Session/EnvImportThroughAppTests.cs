using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A project brings in a <c>.env</c> chosen from anywhere: read, checked key by key, then imported, to the keys <c>keypaste run</c>
/// reads.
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
    public async Task A_file_with_another_name_brings_in_exactly_its_keys_and_stays_as_it_was()
    {
        var file = Path.Combine(_project, "local.env");
        File.WriteAllText(file, $"API_KEY={_apiKey}\nFRESH={_imported}\nDB_URL=replaced_{_dbUrl}\n");
        var before = File.ReadAllBytes(file);
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var project = screen.OpenProject!;

        await project.ImportFileCommand.PressAsync();

        var check = project.Import!;
        Assert.Equal(["DB_URL", "FRESH"], check.Lines.Select(line => line.Name));
        Assert.True(check.Lines[0].IsReplacing);
        Assert.NotNull(check.Same);
        Assert.False(check.AsksAboutFile);

        await check.ImportCommand.PressAsync();

        Assert.False(project.IsImporting);
        Assert.Null(screen.Error);
        Assert.Equal(3, project.Table.Keys.Count);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(File.Exists(Path.Combine(_project, ".env.keypaste")));

        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(
            [new EnvVariable("API_KEY", _apiKey), new EnvVariable("DB_URL", "replaced_" + _dbUrl), new EnvVariable("FRESH", _imported)],
            EnvResolution.List(reread, "dev", "dev").Variables);
    }

    /// <summary>Lines that can't be read are named by their numbers, never quoted; the rest can still come in, and the file they are in stays.</summary>
    [Fact]
    public async Task A_dotenv_with_a_problem_names_the_lines_it_leaves_out_and_not_the_text_and_stays()
    {
        var file = Path.Combine(_project, ".env");
        File.WriteAllText(file, $"FRESH={_imported}\nBROKEN=\"{_imported}\nLOST={_imported}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var project = screen.OpenProject!;
        await project.ImportFileCommand.PressAsync();

        Assert.Equal((2, 3), Assert.Single(project.Import!.LinesLeftOut));
        Assert.Contains("2–3", project.Import.LinesLeftOutLabel, StringComparison.Ordinal);
        Assert.DoesNotContain(_imported, project.Import.LinesLeftOutLabel, StringComparison.Ordinal);
        Assert.False(project.Import.OffersFileChoice);
        Assert.True(project.Import.LeavesFile);
        Assert.Equal(["FRESH"], project.Import.Lines.Select(line => line.Name));

        project.Import.RemovesFile = true;
        await project.Import.ImportCommand.PressAsync();

        Assert.True(File.Exists(file));
        Assert.Empty(project.Files.Folders);
    }

    [Fact]
    public async Task A_checked_file_writes_nothing_until_Import()
    {
        var file = Path.Combine(_project, ".env");
        File.WriteAllText(file, $"FRESH={_imported}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var project = screen.OpenProject!;

        await project.ImportFileCommand.PressAsync();
        Assert.True(project.IsImporting);
        project.Import!.CancelCommand.Press();

        Assert.False(project.IsImporting);
        Assert.True(File.Exists(file));
        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(["API_KEY", "DB_URL"], EnvResolution.List(reread, "dev", "dev").Variables.Select(variable => variable.Key));
    }

    private EnvSetsViewModel Screen() => new(_session, _countdown, _picker);
}
