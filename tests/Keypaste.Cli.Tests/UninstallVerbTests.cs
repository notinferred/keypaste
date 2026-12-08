using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Ownership;
using Microsoft.Win32;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste uninstall</c> lists what keypaste added to this computer and removes it on the person's word, under the
/// harness's folders, its own registry branch on Windows, and a link and login entry that only record what they were asked.
/// </summary>
[Trait("Level", "Integration")]
public sealed class UninstallVerbTests : IDisposable
{
    private const string _holdingKeypaste = """{"mcpServers": {"keypaste": {"command": "k"}}}""";

    private readonly CliHarness _harness = new();
    private readonly HostPlaces _places;
    private readonly BrowserHosts _hosts;
    private readonly RecordingLink _link;
    private readonly RecordingLogin _login = new();
    private readonly XdgLinkHandler _links;

    public UninstallVerbTests()
    {
        _harness.Environment["PATH"] = Path.Combine(_harness.Directory, "bin");
        _harness.Environment["XDG_CONFIG_HOME"] = Path.Combine(_harness.Directory, "config");
        _harness.Environment["LOCALAPPDATA"] = Path.Combine(_harness.Directory, "local");
        _harness.ProcessPath = Path.Combine(_harness.Directory, "app", McpServerLocator.ExecutableName);
        Directory.CreateDirectory(Path.GetDirectoryName(_harness.ProcessPath)!);
        File.WriteAllText(_harness.ProcessPath, string.Empty);

        _places = HostPlaces.From(name => _harness.Environment.GetValueOrDefault(name), McpClientMachine.CurrentPlatform, _harness.HostRegistryRoot);
        Assert.True(HostProgram.TryForTheCli(_harness.ProcessPath, appImage: null, out var program, out var error), error);
        _hosts = new BrowserHosts(_places, OperatingSystem.IsWindows() ? new RegistryHostKeys() : null, program, KeypasteHome.BrowserHostsPath(Home));

        _link = new RecordingLink(Path.Combine(_harness.Directory, ".local", "bin", "keypaste"));
        _harness.TerminalLink = _link;
        _harness.LoginItem = _login;
        _links = new XdgLinkHandler(Path.Combine(_harness.Directory, "data"), Path.Combine(_harness.Directory, "config"), _harness.ProcessPath);
        _harness.LinkHandler = _links;
    }

    private string Home => _harness.Environment[KeypasteHome.EnvironmentVariable];

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_harness.HostRegistryRoot, throwOnMissingSubKey: false);
        }

        _harness.Dispose();
    }

    [Fact]
    public void It_lists_what_keypaste_added_asks_once_and_removes_it_keeping_the_vault_and_keypastes_folder()
    {
        var cursor = SetUpEverything();
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue("y");

        _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("uninstall"));

        Assert.Equal(
            [
                "  AI tool          keypaste in Cursor",
                $"  browser          browser fill in {Chrome}",
                $"  terminal link    {_link.LinkPath}",
                "  open at login    Open at login",
                "  links            keypaste: links opening in keypaste",
                $"  keeps            your vaults, their backups and {Home}",
                "",
                "",
                "Delete the keypaste app to finish.",
            ],
            Lines(_harness.Out));
        Assert.Equal(["Remove these 5 from this computer? [y/N] "], _harness.Prompt.PromptsSeen);
        Assert.Contains("✓ removed keypaste in Cursor", _harness.Err, StringComparison.Ordinal);
        Assert.Contains($"✓ removed {_link.LinkPath}", _harness.Err, StringComparison.Ordinal);

        Assert.DoesNotContain("keypaste", File.ReadAllText(cursor), StringComparison.Ordinal);
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal((1, 1), (_link.Unlinks, _login.Disables));
        Assert.False(File.Exists(_links.EntryPath));
        Assert.True(File.Exists(_harness.VaultPath));
        Assert.True(Directory.Exists(Home));
    }

    [Fact]
    public void No_to_the_question_changes_nothing()
    {
        var cursor = SetUpEverything();
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue("n");

        _harness.AssertExit(CliApp.ExitRefused, _harness.Run("uninstall"));

        Assert.Contains("Cancelled. Nothing was changed.", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste", File.ReadAllText(cursor), StringComparison.Ordinal);
        Assert.True(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal((0, 0), (_link.Unlinks, _login.Disables));
    }

    [Fact]
    public void Without_a_terminal_it_needs_yes_and_changes_nothing()
    {
        SetUpEverything();

        _harness.AssertExit(CliApp.ExitUsageError, _harness.Run("uninstall"));

        Assert.Contains("keypaste uninstall: --yes is required when stdin is not a terminal; nothing was changed", _harness.Err, StringComparison.Ordinal);
        Assert.True(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
    }

    [Fact]
    public void While_the_app_runs_it_refuses_since_the_app_would_set_the_browsers_up_again()
    {
        SetUpEverything();
        Assert.True(AppClaim.TryAcquire(Home, out var app));

        using (app)
        {
            _harness.AssertExit(CliApp.ExitUsageError, _harness.Run("uninstall", "--yes"));
        }

        Assert.Contains("keypaste uninstall: the keypaste app is running; quit it, or use Help › Uninstall keypaste… there. Nothing was changed.", _harness.Err, StringComparison.Ordinal);
        Assert.True(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal((0, 0), (_link.Unlinks, _login.Disables));
    }

    [Fact]
    public void What_it_could_not_remove_is_said_with_the_next_step_and_the_rest_is_removed()
    {
        SetUpEverything();
        _link.Answer = new CliLinkResult(CliLinkOutcome.Cancelled);

        _harness.AssertExit(CliApp.ExitInternalError, _harness.Run("uninstall", "--yes"));

        Assert.Contains($"keypaste uninstall: {_link.LinkPath}: the administrator dialog was cancelled; remove it by hand as keypaste's docs say, or run keypaste uninstall again", _harness.Err, StringComparison.Ordinal);
        Assert.EndsWith("Not finished: remove what's left by hand as keypaste's docs say, then delete the keypaste app.", _harness.Out.TrimEnd(), StringComparison.Ordinal);
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal(1, _login.Disables);
    }

    [Fact]
    public void With_nothing_added_it_asks_nothing_and_says_so()
    {
        _harness.Prompt.Interactive = true;

        _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("uninstall"));

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.EndsWith("keypaste added nothing here that needs removing. Delete the keypaste app to finish.", _harness.Out.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_AI_tool_it_could_not_check_leaves_the_removal_unfinished_and_says_which()
    {
        var vsCode = McpClientCatalog.Find("vscode")!.Configuration!.PathOn(McpClientMachine.From(name => _harness.Environment.GetValueOrDefault(name), McpClientMachine.CurrentPlatform))!;
        Directory.CreateDirectory(Path.GetDirectoryName(vsCode)!);
        File.WriteAllText(vsCode, "{ not json");
        _login.Entry = LoginEntry.Keypaste;

        _harness.AssertExit(CliApp.ExitInternalError, _harness.Run("uninstall", "--yes"));

        Assert.Contains("keypaste uninstall: could not check VS Code: ", _harness.Err, StringComparison.Ordinal);
        Assert.EndsWith("Not finished: keypaste couldn't check VS Code, so keypaste may still be there. Remove it by hand as keypaste's docs say, then delete the keypaste app.", _harness.Out.TrimEnd(), StringComparison.Ordinal);
        Assert.Equal(1, _login.Disables);
        Assert.Equal("{ not json", File.ReadAllText(vsCode));
    }

    [Fact]
    public void A_login_entry_the_person_wrote_is_said_as_left_and_never_removed()
    {
        _login.Entry = LoginEntry.NotKeypaste;
        _harness.Prompt.Interactive = true;

        _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("uninstall"));

        Assert.Contains($"  leaves           Open at login: {_login.Place} is not an entry keypaste wrote", _harness.Out, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(0, _login.Disables);
    }

    [Fact]
    public void Removing_the_link_says_what_it_puts_back()
    {
        _link.State = CliLinkState.ThisCopy;
        _link.BackupExists = true;
        _link.Answer = new CliLinkResult(CliLinkOutcome.Removed) { Restored = true };

        _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("uninstall", "--yes"));

        Assert.Contains($"  terminal link    {_link.LinkPath}, putting back what was there before from {_link.BackupPath}", _harness.Out, StringComparison.Ordinal);
        Assert.Contains($"✓ removed {_link.LinkPath} and put back what was there before, from {_link.BackupPath}", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Its_help_says_browser_fill_is_removed_so_a_later_install_sets_it_up_again()
    {
        _harness.AssertExit(CliApp.ExitSuccess, _harness.Run("uninstall", "--help"));

        Assert.Contains("browser fill is removed rather than turned off, so installing keypaste again", _harness.Out.ReplaceLineEndings(" ").Replace("  ", " ", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static string Chrome => OperatingSystem.IsLinux() ? "Chrome" : "Chrome and Brave";

    private static List<string> Lines(string text) => [.. text.TrimEnd('\n').Split('\n').Select(line => line.TrimEnd('\r'))];

    private string SetUpEverything()
    {
        var cursor = McpClientCatalog.Find("cursor")!.Configuration!.PathOn(McpClientMachine.From(name => _harness.Environment.GetValueOrDefault(name), McpClientMachine.CurrentPlatform))!;
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        File.WriteAllText(cursor, _holdingKeypaste);
        File.WriteAllText(_harness.VaultPath, "a vault");
        Assert.Equal(HostOutcome.On, _hosts.TurnOn(HostBrowser.Chrome).Outcome);
        _link.State = CliLinkState.ThisCopy;
        _login.Entry = LoginEntry.Keypaste;
        Assert.True(_links.KeepCurrent());
        return cursor;
    }

    /// <summary>A link that answers as the test decided and counts its removals, so nothing is unlinked on the machine running the tests.</summary>
    private sealed class RecordingLink(string linkPath) : ICliLink
    {
        public string LinkPath => linkPath;

        public string BackupPath => linkPath + ".keypaste-backup";

        internal CliLinkState State { get; set; } = CliLinkState.Absent;

        internal CliLinkResult? Answer { get; set; }

        internal bool BackupExists { get; set; }

        internal int Unlinks { get; private set; }

        public CliLinkStatus Read() => new(State, LinkPath, LinkedTo: null, BackupPath, BackupExists, DirectoryOnPath: true, Translocated: false);

        public CliLinkResult Link() => throw new InvalidOperationException("uninstall never links");

        public CliLinkResult Replace() => throw new InvalidOperationException("uninstall never replaces");

        public CliLinkResult Unlink()
        {
            Unlinks++;

            if (Answer is { } answer)
            {
                return answer;
            }

            State = CliLinkState.Absent;
            return new CliLinkResult(CliLinkOutcome.Removed);
        }

        public bool KeepCurrent() => false;
    }

    /// <summary>A login entry that only records what it was asked.</summary>
    private sealed class RecordingLogin : ILoginItem
    {
        internal int Disables { get; private set; }

        public bool IsEnabled => false;

        public LoginEntry Entry { get; set; }

        public string Place => "~/Library/LaunchAgents/com.keypaste.app.plist";

        public bool Enable() => throw new InvalidOperationException("uninstall never turns Open at login on");

        public bool Disable()
        {
            Disables++;
            Entry = LoginEntry.None;
            return true;
        }
    }
}
