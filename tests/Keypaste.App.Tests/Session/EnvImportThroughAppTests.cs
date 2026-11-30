using Keypaste.App.Clipboard;
using Keypaste.App.Session;
using Keypaste.App.Tests.Clipboard;
using Keypaste.App.ViewModels;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.Session;

/// <summary>
/// The Environments screen imports a chosen <c>.env</c>: read and checked whole, previewed by name, and written only once
/// confirmed, to the keys <c>keypaste run</c> reads.
/// </summary>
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

        _session = new AppVaultSession(new ManualClock(AppClock.Start), home: _fixture.Home);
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
    public async Task Importing_a_dotenv_stores_exactly_its_keys_and_the_preview_never_shows_a_value()
    {
        var file = Path.Combine(_project, ".env");
        File.WriteAllText(file, $"API_KEY={_apiKey}\nFRESH={_imported}\nDB_URL=replaced_{_dbUrl}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var import = screen.OpenProject!.Import;

        await import.ChooseCommand.PressAsync();

        Assert.True(import.IsPreviewing);
        Assert.Equal(
            ["API_KEY  unchanged", "DB_URL  replaces the value on env/dev/.env, which keeps it in history", "FRESH  new on env/dev/.env"],
            import.Rows);
        Assert.DoesNotContain(import.Rows, row => row.Contains(_imported, StringComparison.Ordinal) || row.Contains(_apiKey, StringComparison.Ordinal));

        import.ConfirmCommand.Press();

        Assert.False(import.IsPreviewing);
        Assert.Null(screen.Error);
        Assert.Contains("Imported 2 variables into dev/dev.", screen.Notice, StringComparison.Ordinal);
        Assert.DoesNotContain(_imported, screen.Notice, StringComparison.Ordinal);
        Assert.Equal(3, screen.OpenProject.Count);
        Assert.True(File.Exists(file));

        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(
            [new EnvVariable("API_KEY", _apiKey), new EnvVariable("DB_URL", "replaced_" + _dbUrl), new EnvVariable("FRESH", _imported)],
            EnvResolution.List(reread, "dev", "dev").Variables);
    }

    [Fact]
    public async Task A_previewed_import_writes_nothing_until_it_is_confirmed()
    {
        var file = Path.Combine(_project, ".env");
        File.WriteAllText(file, $"FRESH={_imported}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        var import = screen.OpenProject!.Import;

        await import.ChooseCommand.PressAsync();
        Assert.True(import.IsPreviewing);
        import.CancelCommand.Press();

        Assert.False(import.IsPreviewing);
        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(["API_KEY", "DB_URL"], EnvResolution.List(reread, "dev", "dev").Variables.Select(variable => variable.Key));
    }

    [Fact]
    public async Task A_dotenv_with_a_problem_imports_nothing_and_names_the_line_not_the_text()
    {
        var file = Path.Combine(_project, ".env");
        File.WriteAllText(file, $"FRESH={_imported}\nBROKEN=\"{_imported}\n");
        _picker.DotEnvPath = file;

        using var screen = Screen();
        screen.OpenCommand.Press("dev");
        await screen.OpenProject!.Import.ChooseCommand.PressAsync();

        Assert.False(screen.OpenProject.Import.IsPreviewing);
        Assert.Contains("nothing was imported", screen.Error, StringComparison.Ordinal);
        Assert.Contains("line 2", screen.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(_imported, screen.Error, StringComparison.Ordinal);

        using var reread = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.DoesNotContain(EnvResolution.List(reread, "dev", "dev").Variables, variable => variable.Key == "FRESH");
    }

    private EnvSetsViewModel Screen() => new(_session, _countdown, _picker);
}
