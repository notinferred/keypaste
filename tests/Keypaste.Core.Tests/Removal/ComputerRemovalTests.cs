using System.Text;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;
using Microsoft.Win32;
using Xunit;

namespace Keypaste.Core.Tests.Removal;

/// <summary>
/// Removing keypaste from this computer lists exactly what keypaste added and removes only that, under a temporary home, a
/// throwaway registry branch on Windows, and a link and login entry that only record what they were asked.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ComputerRemovalTests : IDisposable
{
    private const string _holdingKeypaste = """{"mcpServers": {"keypaste": {"command": "k"}, "other": {}}}""";

    private readonly string _root = Directory.CreateTempSubdirectory("keypaste-removal-").FullName;
    private readonly string _registryRoot = $@"Software\keypaste-tests\{Guid.NewGuid():n}";
    private readonly Dictionary<string, string> _variables;
    private readonly HostPlaces _places;
    private readonly BrowserHosts _hosts;

    public ComputerRemovalTests()
    {
        var home = Path.Combine(_root, "home");
        _variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOME"] = home,
            ["USERPROFILE"] = home,
            ["XDG_CONFIG_HOME"] = Path.Combine(home, ".config"),
            ["APPDATA"] = Path.Combine(home, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(home, "AppData", "Local"),
            ["PATH"] = Path.Combine(_root, "bin"),
        };

        var program = Path.Combine(_root, "app", OperatingSystem.IsWindows() ? "keypaste.exe" : "keypaste");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllText(program, string.Empty);

        _places = HostPlaces.From(name => _variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform, _registryRoot);
        _hosts = new BrowserHosts(_places, OperatingSystem.IsWindows() ? new RegistryHostKeys() : null, new HostProgram(program), Path.Combine(home, ".keypaste", "browser-hosts.toml"));
    }

    private static McpClient Cursor => McpClientCatalog.Find("cursor")!;

    private static McpClient VsCode => McpClientCatalog.Find("vscode")!;

    private McpClientMachine Machine => McpClientMachine.From(name => _variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform);

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_registryRoot, throwOnMissingSubKey: false);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void It_lists_what_keypaste_added_and_removes_it_leaving_every_other_programs_part()
    {
        var cursor = Seed(Cursor, _holdingKeypaste);
        Assert.Equal(HostOutcome.On, _hosts.TurnOn(HostBrowser.Chrome).Outcome);
        Assert.Equal(HostOutcome.On, _hosts.TurnOn(HostBrowser.Firefox).Outcome);
        var link = new RecordingLink(CliLinkState.ThisCopy);
        var login = new RecordingLogin(LoginEntry.Keypaste);
        var links = new XdgLinkHandler(Path.Combine(_root, "data"), Path.Combine(_root, "config"), "/opt/keypaste/keypaste");
        Assert.True(links.KeepCurrent());
        var removal = Removal(link, login, links);

        var plan = removal.Plan();

        Assert.Equal(
            [
                (RemovalKind.AiTool, "Cursor"),
                (RemovalKind.Browser, OperatingSystem.IsLinux() ? "Chrome" : "Chrome and Brave"),
                (RemovalKind.Browser, "Firefox and LibreWolf"),
                (RemovalKind.TerminalLink, RecordingLink.Location),
                (RemovalKind.OpenAtLogin, "Open at login"),
                (RemovalKind.LinkHandler, "keypaste: links"),
            ],
            plan.Steps.Select(step => (step.Kind, step.Name)));
        Assert.Empty(plan.Unchecked);
        Assert.Empty(plan.LeftAlone);

        var results = removal.Remove(plan);

        Assert.All(results, result => Assert.True(result.Removed, result.Reason));
        Assert.DoesNotContain("keypaste", File.ReadAllText(cursor), StringComparison.Ordinal);
        Assert.Contains("other", File.ReadAllText(cursor), StringComparison.Ordinal);
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Firefox)));
        Assert.Equal((1, 1), (link.Unlinks, login.Disables));
        Assert.False(File.Exists(links.EntryPath));
        Assert.True(removal.Plan().IsEmpty);
    }

    [Fact]
    public void A_browser_another_program_answers_and_a_link_keypaste_did_not_write_are_never_listed()
    {
        PlantOther(HostBrowser.Edge);
        var link = new RecordingLink(CliLinkState.Foreign);

        var plan = Removal(link, new RecordingLogin(LoginEntry.None)).Plan();

        Assert.True(plan.IsEmpty);
        Assert.Equal(HostState.Other, _hosts.Read(HostBrowser.Edge).State);
        Assert.Equal(0, link.Unlinks);
    }

    [Fact]
    public void A_tool_keypaste_cannot_read_is_named_and_left_as_it_is()
    {
        var unreadable = Seed(VsCode, "{ not json");

        var plan = Removal(link: null, login: null).Plan();

        Assert.True(plan.IsEmpty);
        var tool = Assert.Single(plan.Unchecked);
        Assert.Equal("VS Code", tool.Name);
        Assert.NotEmpty(tool.Reason);
        Assert.Equal("{ not json", File.ReadAllText(unreadable));
    }

    [Fact]
    public void One_step_that_fails_is_said_and_the_rest_are_still_removed()
    {
        Assert.Equal(HostOutcome.On, _hosts.TurnOn(HostBrowser.Edge).Outcome);
        var link = new RecordingLink(CliLinkState.ThisCopy) { Answer = new CliLinkResult(CliLinkOutcome.Cancelled) };
        var login = new RecordingLogin(LoginEntry.Keypaste) { Fails = true };
        var removal = Removal(link, login);

        var results = removal.Remove(removal.Plan());

        Assert.Equal(
            [
                (RemovalKind.Browser, (string?)null),
                (RemovalKind.TerminalLink, "the administrator dialog was cancelled"),
                (RemovalKind.OpenAtLogin, "it could not be removed"),
            ],
            results.Select(result => (result.Step.Kind, result.Reason)));
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Edge)));
    }

    [Fact]
    public void A_browser_taken_out_is_not_kept_turned_off_so_a_later_keypaste_sets_it_up_again()
    {
        Assert.Equal(HostOutcome.On, _hosts.TurnOn(HostBrowser.Chromium).Outcome);
        var removal = Removal(link: null, login: null);

        removal.Remove(removal.Plan());

        Assert.Equal((HostState.NotSetUp, false), (_hosts.Read(HostBrowser.Chromium).State, _hosts.Read(HostBrowser.Chromium).TurnedOff));

        Directory.CreateDirectory(Path.Combine(_places.ProfileFolders(HostBrowser.Chromium)[0], "Default", "Extensions", BrowserIdentity.ChromeWebStore.Id, "1.0.0_0"));
        Assert.Contains(_hosts.SetUpFound().SetUp, change => change is { Browser: HostBrowser.Chromium, Outcome: HostOutcome.On });
    }

    [Fact]
    public void A_login_entry_or_link_handler_the_person_wrote_is_listed_as_left_alone_and_never_removed()
    {
        var login = new RecordingLogin(LoginEntry.NotKeypaste);
        var links = new XdgLinkHandler(Path.Combine(_root, "data"), Path.Combine(_root, "config"), "/opt/keypaste/keypaste");
        Directory.CreateDirectory(Path.GetDirectoryName(links.EntryPath)!);
        File.WriteAllText(links.EntryPath, "[Desktop Entry]\nName=mine\n");
        var removal = Removal(link: null, login, links);

        var plan = removal.Plan();

        Assert.True(plan.IsEmpty);
        Assert.Equal(
            [
                new RemovalNote("Open at login", $"{login.Place} is not an entry keypaste wrote"),
                new RemovalNote("keypaste: links", $"{links.EntryPath} is not an entry keypaste wrote"),
            ],
            plan.LeftAlone);
        Assert.Empty(removal.Remove(plan));
        Assert.Equal(0, login.Disables);
        Assert.Equal("[Desktop Entry]\nName=mine\n", File.ReadAllText(links.EntryPath));
    }

    [Fact]
    public void A_terminal_link_with_a_backup_says_it_puts_the_backup_back()
    {
        var link = new RecordingLink(CliLinkState.ThisCopy) { BackupExists = true, Answer = new CliLinkResult(CliLinkOutcome.Removed) { Restored = true } };
        var removal = Removal(link, login: null);

        var plan = removal.Plan();
        var step = Assert.Single(plan.Steps);
        Assert.Equal(link.BackupPath, step.Restores);

        Assert.True(Assert.Single(removal.Remove(plan)).Restored);
    }

    [Fact]
    public void Browsers_keypaste_could_not_read_are_unchecked()
    {
        var plan = new ComputerRemoval(Machine, new NothingRuns()) { BrowsersUnreadable = "the browsers' folders are unknown" }.Plan();

        Assert.Equal([new RemovalNote("browser fill", "the browsers' folders are unknown")], plan.Unchecked);
    }

    [Fact]
    public void On_Windows_a_key_naming_keypastes_own_manifest_that_is_gone_is_listed_and_removed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows paths compare as Windows reads them");

        var places = _places;
        var registry = new MemoryRegistry();
        var hosts = new BrowserHosts(places, registry, new HostProgram(Path.Combine(_root, "app", "keypaste.exe")));
        registry.Keys[places.RegistryKey(HostBrowser.Edge)] = places.ManifestFile(HostBrowser.Edge)!;
        registry.Keys[places.RegistryKey(HostBrowser.Chromium)] = Path.Combine(_root, "other", "host.json");
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { Browsers = hosts };

        var plan = removal.Plan();

        Assert.Equal([(RemovalKind.Browser, "Edge")], plan.Steps.Select(step => (step.Kind, step.Name)));
        Assert.All(removal.Remove(plan), result => Assert.True(result.Removed, result.Reason));
        Assert.False(registry.Keys.ContainsKey(places.RegistryKey(HostBrowser.Edge)));
        Assert.True(registry.Keys.ContainsKey(places.RegistryKey(HostBrowser.Chromium)));
    }

    private ComputerRemoval Removal(ICliLink? link, ILoginItem? login, XdgLinkHandler? links = null) =>
        new(Machine, new NothingRuns()) { Browsers = _hosts, TerminalLink = link, Login = login, LinkHandler = links };

    private string Seed(McpClient client, string text)
    {
        var path = client.Configuration!.PathOn(Machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // Another program's manifest, where the browser looks: its own file named by the key on Windows.
    private void PlantOther(HostBrowser browser)
    {
        var file = OperatingSystem.IsWindows() ? Path.Combine(_root, "other", $"{browser}.json") : _places.ManifestFile(browser)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"name":"com.keypaste.browser","description":"another","path":"/opt/other/host","type":"stdio","allowed_origins":[]}""");

        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.CreateSubKey(_places.RegistryKey(browser));
            key.SetValue(null, file);
        }
    }

    /// <summary>Starts nothing: every AI tool here is configured by its file.</summary>
    private sealed class NothingRuns : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout) =>
            new(ToolFound: false, ExitCode: -1, string.Empty, string.Empty);
    }

    /// <summary>A link that answers as the test decided and counts its removals, so nothing is unlinked on the machine running the tests.</summary>
    private sealed class RecordingLink(CliLinkState state) : ICliLink
    {
        internal const string Location = "/home/person/.local/bin/keypaste";

        private CliLinkState _state = state;

        public string LinkPath => Location;

        public string BackupPath => Location + ".keypaste-backup";

        internal CliLinkResult? Answer { get; init; }

        internal bool BackupExists { get; init; }

        internal int Unlinks { get; private set; }

        public CliLinkStatus Read() => new(_state, LinkPath, LinkedTo: null, BackupPath, BackupExists, DirectoryOnPath: true, Translocated: false);

        public CliLinkResult Link() => throw new InvalidOperationException("a removal never links");

        public CliLinkResult Replace() => throw new InvalidOperationException("a removal never replaces");

        public CliLinkResult Unlink()
        {
            Unlinks++;

            if (Answer is { } answer)
            {
                return answer;
            }

            _state = CliLinkState.Absent;
            return new CliLinkResult(CliLinkOutcome.Removed);
        }

        public bool KeepCurrent() => false;
    }

    /// <summary>A login entry that only records what it was asked.</summary>
    private sealed class RecordingLogin(LoginEntry entry) : ILoginItem
    {
        internal bool Fails { get; init; }

        internal int Disables { get; private set; }

        public bool IsEnabled => false;

        public LoginEntry Entry { get; private set; } = entry;

        public string Place => "/home/person/.config/autostart/keypaste.desktop";

        public bool Enable() => throw new InvalidOperationException("a removal never turns Open at login on");

        public bool Disable()
        {
            Disables++;
            Entry = Fails ? Entry : LoginEntry.None;
            return !Fails;
        }
    }

    /// <summary>Default values of keys, as Windows' registry holds them, in memory.</summary>
    private sealed class MemoryRegistry : IHostRegistry
    {
        internal Dictionary<string, string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Read(string key) => Keys.GetValueOrDefault(key);

        public bool Write(string key, string value)
        {
            Keys[key] = value;
            return true;
        }

        public bool Delete(string key)
        {
            Keys.Remove(key);
            return true;
        }
    }
}
