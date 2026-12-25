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

    private const string _entry = "\"keypaste\" under \"mcpServers\"";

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

    private static McpClient ClaudeCode => McpClientCatalog.Find("claude-code")!;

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
    public void The_settings_file_kept_from_before_keypaste_is_named_with_its_tool_and_stays()
    {
        var cursor = Seed(Cursor, _holdingKeypaste);
        File.WriteAllText(cursor + ".keypaste-backup", "before keypaste");
        var removal = Removal(new RecordingLink(CliLinkState.Absent), new RecordingLogin(LoginEntry.None));

        var plan = removal.Plan();
        removal.Remove(plan);

        Assert.Equal([new ToolOriginal("Cursor", McpConfigFile.BackupPath(cursor))], plan.Originals);
        Assert.Equal("before keypaste", File.ReadAllText(cursor + ".keypaste-backup"));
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

        Assert.Empty(plan.Steps);
        Assert.Empty(plan.Unchecked);
        var tool = Assert.Single(plan.ToolsLeft);
        Assert.Equal(("VS Code", false, "\"keypaste\" under \"servers\"", unreadable), (tool.Tool, tool.Holds, tool.Entry, tool.Path));
        Assert.NotEmpty(tool.Reason);
        Assert.Equal("{ not json", File.ReadAllText(unreadable));
    }

    /// <summary>Looking starts no AI tool; removing starts only the command of a tool that holds keypaste, which takes it out.</summary>
    [Fact]
    public void An_AI_tools_command_starts_only_once_the_person_removes_and_only_where_keypaste_is()
    {
        var claude = Seed(ClaudeCode, _holdingKeypaste);
        var codex = Seed(McpClientCatalog.Find("codex")!, "model = \"o\"\n");
        Plant("claude");
        Plant("codex");
        var tools = new ToolCommands(starts: true) { Takes = () => File.WriteAllText(claude, """{"mcpServers": {"other": {}}}""") };
        var removal = new ComputerRemoval(Machine, tools);

        var plan = removal.Plan();

        Assert.Equal([(RemovalKind.AiTool, "Claude Code")], plan.Steps.Select(step => (step.Kind, step.Name)));
        Assert.Empty(plan.Unchecked);
        Assert.Empty(tools.Calls);

        var result = Assert.Single(removal.Remove(plan));

        Assert.True(result.Removed, result.Reason);
        Assert.Equal(["claude mcp remove --scope user keypaste"], tools.Calls);
        Assert.True(removal.Plan().IsEmpty);
        Assert.Equal("model = \"o\"\n", File.ReadAllText(codex));
    }

    /// <summary>A tool whose command is there but doesn't start still holds keypaste, so it is left for the person with its file, and the rest goes.</summary>
    [Fact]
    public void An_AI_tool_whose_command_does_not_start_is_listed_and_said_to_be_left()
    {
        var claude = Seed(ClaudeCode, _holdingKeypaste);
        var cursor = Seed(Cursor, _holdingKeypaste);
        Plant("claude");
        var tools = new ToolCommands(starts: false);
        var removal = new ComputerRemoval(Machine, tools);

        var plan = removal.Plan();

        Assert.Equal(["Claude Code", "Cursor"], plan.Connected.Order(StringComparer.Ordinal));
        Assert.Empty(tools.Calls);

        var results = removal.Remove(plan).ToDictionary(result => result.Step.Name);

        Assert.Equal(new ToolLeft("Claude Code", "Claude Code could not be started", Holds: true, _entry, claude), results["Claude Code"].ToolLeft);
        Assert.False(results["Claude Code"].Removed);
        Assert.True(results["Cursor"].Removed, results["Cursor"].Reason);
        Assert.Equal(_holdingKeypaste, File.ReadAllText(claude));
        Assert.DoesNotContain("keypaste", File.ReadAllText(cursor), StringComparison.Ordinal);
    }

    /// <summary>The tool's settings decide whether keypaste is gone, not its command's word.</summary>
    [Fact]
    public void A_tool_whose_command_succeeds_but_leaves_the_entry_is_not_said_to_be_removed()
    {
        var claude = Seed(ClaudeCode, _holdingKeypaste);
        Plant("claude");
        var removal = new ComputerRemoval(Machine, new ToolCommands(starts: true));

        var result = Assert.Single(removal.Remove(removal.Plan()));

        Assert.False(result.Removed);
        Assert.Equal(new ToolLeft("Claude Code", "Claude Code said it was removed, but it is still there", Holds: true, _entry, claude), result.ToolLeft);
    }

    [Fact]
    public void A_tool_whose_settings_stop_reading_during_the_removal_is_not_said_to_be_removed()
    {
        var claude = Seed(ClaudeCode, _holdingKeypaste);
        Plant("claude");
        var removal = new ComputerRemoval(Machine, new ToolCommands(starts: true) { Takes = () => File.WriteAllText(claude, "{ not json") });

        var left = Assert.Single(removal.Remove(removal.Plan())).ToolLeft;

        Assert.Equal((false, claude), (left?.Holds, left?.Path));
        Assert.Contains(claude, left!.Reason, StringComparison.Ordinal);
    }

    /// <summary>A tool that holds no keypaste is never mentioned, whatever is wrong with its command.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_AI_tool_without_keypaste_is_not_mentioned_when_its_command_does_not_start(bool unusable)
    {
        Seed(ClaudeCode, """{"mcpServers": {"other": {}}}""");
        var machine = unusable ? Unusable("claude") : Machine;
        Plant("codex");
        var tools = new ToolCommands(starts: false);

        var plan = new ComputerRemoval(machine, tools).Plan();

        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.ToolsLeft);
        Assert.Empty(tools.Calls);
    }

    /// <summary>keypaste in a tool whose command is gone, or not where keypaste looks, is left for the person with the tool's file, and nothing is started.</summary>
    [Theory]
    [InlineData("claude-code", "claude", _entry, _holdingKeypaste, false)]
    [InlineData("claude-code", "claude", _entry, _holdingKeypaste, true)]
    [InlineData("codex", "codex", "[mcp_servers.keypaste]", "[mcp_servers.keypaste]\ncommand = \"k\"\n", false)]
    public void An_AI_tool_whose_command_is_not_found_is_listed_as_left_with_its_file(string id, string command, string entry, string settings, bool deadLink)
    {
        var tool = McpClientCatalog.Find(id)!;
        var file = Seed(tool, settings);

        if (deadLink)
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a link needs a right most Windows accounts lack");
            Directory.CreateDirectory(_variables["PATH"]);
            File.CreateSymbolicLink(Path.Combine(_variables["PATH"], command), Path.Combine(_root, "gone"));
        }

        var tools = new ToolCommands(starts: false);
        var removal = new ComputerRemoval(Machine, tools);
        var plan = removal.Plan();

        Assert.False(plan.IsEmpty);
        Assert.Empty(plan.Connected);
        Assert.Equal([new ToolLeft(tool.DisplayName, $"its command, {command}, was not found", Holds: true, entry, file)], plan.ToolsLeft);
        Assert.Empty(removal.Remove(plan));
        Assert.Empty(tools.Calls);
        Assert.Equal(settings, File.ReadAllText(file));
    }

    [Fact]
    public void An_AI_tool_whose_command_keypaste_cannot_start_is_listed_as_left_with_why()
    {
        var claude = Seed(ClaudeCode, _holdingKeypaste);
        var machine = Unusable("claude");
        var tools = new ToolCommands(starts: true);

        var plan = new ComputerRemoval(machine, tools).Plan();

        var left = Assert.Single(plan.ToolsLeft);
        Assert.Equal(("Claude Code", true, claude), (left.Tool, left.Holds, left.Path));
        Assert.Contains(OperatingSystem.IsWindows() ? "cannot start without cmd.exe" : "needs Node", left.Reason, StringComparison.Ordinal);
        Assert.Empty(plan.Steps);
        Assert.Empty(tools.Calls);
    }

    /// <summary>A healthy tool under nvm, off the short PATH an app opened from Finder has, is found and started with the node beside it.</summary>
    [Fact]
    public void An_AI_tool_nvm_holds_is_found_off_PATH_and_keypaste_taken_out_of_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a Windows app has the person's whole PATH");
        var claude = Seed(ClaudeCode, _holdingKeypaste);
        var bin = Path.Combine(_variables["HOME"], ".nvm", "versions", "node", "v24.0.0", "bin");
        Plant("claude", bin, "#!/usr/bin/env node\n");
        Plant("node", bin);
        Assert.Equal([bin], Machine.ForARemoval().NodeFolders);
        Assert.True(Machine.ForARemoval().LooksInInstallFolders);
        var tools = new ToolCommands(starts: true) { Takes = () => File.WriteAllText(claude, "{}") };

        // The install folders hold the real tools of the computer the test runs on, so only nvm's are searched here.
        var removal = new ComputerRemoval(Machine with { NodeFolders = [bin] }, tools);
        var result = Assert.Single(removal.Remove(removal.Plan()));

        Assert.True(result.Removed, result.Reason);
        Assert.Equal([$"node {Path.Combine(bin, "claude")} mcp remove --scope user keypaste"], tools.Calls);
    }

    /// <summary>Each version of Node nvm holds may have its own Claude Code, and an abandoned one could rewrite settings a later one keeps, so the newest is used.</summary>
    [Fact]
    public void The_newest_Node_nvm_holds_is_searched_first_compared_as_versions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a Windows app has the person's whole PATH");
        var claude = Seed(ClaudeCode, _holdingKeypaste);
        var nvm = Path.Combine(_variables["HOME"], ".nvm", "versions", "node");
        string[] bins = [.. new[] { "v22.1.0", "v18.20.4", "v9.11.2" }.Select(version => Path.Combine(nvm, version, "bin"))];

        foreach (var bin in bins.Reverse())
        {
            Plant("claude", bin, "#!/usr/bin/env node\n");
            Plant("node", bin);
        }

        Assert.Equal(bins, Machine.ForARemoval().NodeFolders);
        var tools = new ToolCommands(starts: true) { Takes = () => File.WriteAllText(claude, "{}") };
        var removal = new ComputerRemoval(Machine with { NodeFolders = Machine.ForARemoval().NodeFolders }, tools);

        Assert.True(Assert.Single(removal.Remove(removal.Plan())).Removed);
        Assert.Equal([$"node {Path.Combine(bins[0], "claude")} mcp remove --scope user keypaste"], tools.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_AI_tool_whose_settings_do_not_read_is_named_found_or_not_without_being_started(bool found)
    {
        var claude = Seed(ClaudeCode, "{ not json");

        if (found)
        {
            Plant("claude");
        }

        var tools = new ToolCommands(starts: true);
        var removal = new ComputerRemoval(Machine, tools);

        var plan = removal.Plan();

        var left = Assert.Single(plan.ToolsLeft);
        Assert.Equal(("Claude Code", false, _entry, claude), (left.Tool, left.Holds, left.Entry, left.Path));
        Assert.Contains(claude, left.Reason, StringComparison.Ordinal);
        Assert.Empty(removal.Remove(plan));
        Assert.Empty(tools.Calls);
        Assert.Equal("{ not json", File.ReadAllText(claude));
    }

    /// <summary>Settings moved where keypaste doesn't look are only a question where the tool is installed, as <c>keypaste doctor</c> has it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_AI_tool_whose_settings_were_moved_is_named_only_where_it_is_installed(bool found)
    {
        _variables["CLAUDE_CONFIG_DIR"] = Path.Combine(_root, "elsewhere");

        if (found)
        {
            Plant("claude");
        }

        var plan = new ComputerRemoval(Machine, new NothingRuns()).Plan();

        Assert.Equal(found ? [("Claude Code", false, null)] : [], plan.ToolsLeft.Select(left => (left.Tool, left.Holds, left.Path)));
    }

    [Fact]
    public void Browser_fill_that_could_not_be_read_is_unchecked_and_no_AI_tool()
    {
        var plan = new ComputerRemoval(Machine, new NothingRuns()) { BrowsersUnreadable = "no home" }.Plan();

        Assert.Equal([new RemovalNote("browser fill", "no home")], plan.Unchecked);
        Assert.Empty(plan.ToolsLeft);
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
    public void A_bare_AppImages_menu_entry_is_listed_and_removed_with_its_icons()
    {
        var mount = Path.Combine(_root, "mount", "usr", "share", "icons", "hicolor");
        Directory.CreateDirectory(Path.Combine(mount, "scalable", "apps"));
        Directory.CreateDirectory(Path.Combine(mount, "256x256", "apps"));
        File.WriteAllText(Path.Combine(mount, "scalable", "apps", "com.keypaste.app.svg"), "<svg/>");
        File.WriteAllText(Path.Combine(mount, "256x256", "apps", "com.keypaste.app.png"), "png");
        Assert.True(new XdgMenuEntry(Path.Combine(_root, "data"), "/home/sam/keypaste.AppImage", Path.Combine(_root, "mount")).KeepCurrent());
        var menu = new XdgMenuEntry(Path.Combine(_root, "data"));
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { MenuEntry = menu };

        var plan = removal.Plan();

        Assert.Equal([(RemovalKind.MenuEntry, "the applications menu")], plan.Steps.Select(step => (step.Kind, step.Name)));
        Assert.All(removal.Remove(plan), result => Assert.True(result.Removed, result.Reason));
        Assert.False(File.Exists(menu.EntryPath));
        Assert.DoesNotContain(menu.IconPaths, File.Exists);
        Assert.True(removal.Plan().IsEmpty);
    }

    [Fact]
    public void A_menu_entry_the_person_wrote_is_listed_as_left_alone_and_never_removed()
    {
        var menu = new XdgMenuEntry(Path.Combine(_root, "data"));
        Directory.CreateDirectory(Path.GetDirectoryName(menu.EntryPath)!);
        File.WriteAllText(menu.EntryPath, "[Desktop Entry]\nName=mine\n");
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { MenuEntry = menu };

        var plan = removal.Plan();

        Assert.True(plan.IsEmpty);
        Assert.Equal([new RemovalNote("the applications menu", $"{menu.EntryPath} is not an entry keypaste wrote")], plan.LeftAlone);
        Assert.Equal("[Desktop Entry]\nName=mine\n", File.ReadAllText(menu.EntryPath));
    }

    [Fact]
    public void Touch_ID_keys_are_listed_and_deleted_and_none_lists_nothing()
    {
        var keys = new RecordingTouchIdKeys { Held = true };
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { TouchIdKeys = keys };

        var plan = removal.Plan();

        Assert.Equal([(RemovalKind.TouchIdKeys, "Touch ID keys")], plan.Steps.Select(step => (step.Kind, step.Name)));
        Assert.Equal(0, keys.Deletes);
        Assert.All(removal.Remove(plan), result => Assert.True(result.Removed, result.Reason));
        Assert.Equal(1, keys.Deletes);

        var after = removal.Plan();
        Assert.True(after.IsEmpty);
        Assert.Empty(after.Unchecked);
    }

    [Fact]
    public void A_keychain_keypaste_could_not_read_is_left_without_leaving_the_removal_unfinished_and_one_that_refuses_a_delete_says_why()
    {
        var unread = new ComputerRemoval(Machine, new NothingRuns()) { TouchIdKeys = new RecordingTouchIdKeys { Unreadable = "the keychain refused, status -25291" } }.Plan();

        Assert.True(unread.IsEmpty);
        Assert.Empty(unread.Unchecked);
        Assert.Equal([new RemovalNote("Touch ID keys", "not checked (the keychain refused, status -25291); a key left there opens nothing")], unread.LeftAlone);

        var keys = new RecordingTouchIdKeys { Held = true, DeleteFails = "the keychain refused, status -25308" };
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { TouchIdKeys = keys };

        Assert.Equal("the keychain refused, status -25308", Assert.Single(removal.Remove(removal.Plan())).Reason);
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

    [Fact]
    public void Keypastes_Windows_Hello_key_is_listed_last_and_deleted()
    {
        var key = new RecordingHelloKey(WindowsHelloKeyPresence.Present);
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { Login = new RecordingLogin(LoginEntry.Keypaste), WindowsHelloKey = key };

        var plan = removal.Plan();

        Assert.Equal(
            [(RemovalKind.OpenAtLogin, "Open at login"), (RemovalKind.WindowsHelloKey, "Windows Hello key")],
            plan.Steps.Select(step => (step.Kind, step.Name)));
        Assert.Equal(0, key.Deletes);

        Assert.All(removal.Remove(plan), result => Assert.True(result.Removed, result.Reason));
        Assert.Equal(1, key.Deletes);
        Assert.True(removal.Plan().IsEmpty);
    }

    [Fact]
    public void With_no_Windows_Hello_key_nothing_is_listed_or_deleted()
    {
        var key = new RecordingHelloKey(WindowsHelloKeyPresence.Absent);
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { WindowsHelloKey = key };

        var plan = removal.Plan();

        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.Unchecked);
        Assert.Empty(removal.Remove(plan));
        Assert.Equal(0, key.Deletes);
    }

    [Fact]
    public void A_Windows_Hello_key_Windows_did_not_answer_for_is_left_without_leaving_the_removal_unfinished_and_never_deleted()
    {
        var key = new RecordingHelloKey(WindowsHelloKeyPresence.Unknown) { Reason = "Windows Hello did not answer: busy" };
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { WindowsHelloKey = key };

        var plan = removal.Plan();

        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.Unchecked);
        Assert.Equal([new RemovalNote("Windows Hello key", "not checked (Windows Hello did not answer: busy); a key left there opens nothing")], plan.LeftAlone);
        Assert.Equal(0, key.Deletes);
    }

    [Fact]
    public void A_Windows_Hello_key_that_could_not_be_deleted_says_why_and_the_rest_are_still_removed()
    {
        var key = new RecordingHelloKey(WindowsHelloKeyPresence.Present) { DeleteFails = "Windows Hello still holds it" };
        var login = new RecordingLogin(LoginEntry.Keypaste);
        var removal = new ComputerRemoval(Machine, new NothingRuns()) { Login = login, WindowsHelloKey = key };

        var results = removal.Remove(removal.Plan());

        Assert.Equal(
            [(RemovalKind.OpenAtLogin, (string?)null), (RemovalKind.WindowsHelloKey, "Windows Hello still holds it")],
            results.Select(result => (result.Step.Kind, result.Reason)));
        Assert.Equal((1, 1), (login.Disables, key.Deletes));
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

    // A tool's command on this computer's PATH, which nothing runs: a runner of the test's answers for it.
    private void Plant(string command, string? folder = null, string text = "#!/bin/sh\n", string extension = ".exe")
    {
        var path = Path.Combine(folder ?? _variables["PATH"], OperatingSystem.IsWindows() ? command + extension : command);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // A machine where the tool's command is there but keypaste can't start it: a batch launcher of no known shape, or a script whose node is nowhere.
    private McpClientMachine Unusable(string command)
    {
        if (OperatingSystem.IsWindows())
        {
            _variables["PATHEXT"] = ".EXE;.CMD";
            Plant(command, text: "@echo off\r\n", extension: ".cmd");
            return Machine;
        }

        var folder = Path.Combine(_root, "versions");
        Plant(command, folder, "#!/usr/bin/env node\n");
        return Machine with { NodeFolders = [folder] };
    }

    /// <summary>Records each command an AI tool would be started with, and answers as one that starts or doesn't.</summary>
    private sealed class ToolCommands(bool starts) : IProcessRunner
    {
        internal List<string> Calls { get; } = [];

        internal Action? Takes { get; init; }

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Calls.Add($"{Path.GetFileNameWithoutExtension(fileName)} {string.Join(' ', arguments)}");

            if (starts)
            {
                Takes?.Invoke();
            }

            return new ProcessResult(ToolFound: starts, ExitCode: starts ? 0 : -1, string.Empty, string.Empty);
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

    /// <summary>A Windows Hello key that answers as the test decided and counts its deletes, so no test reaches Windows Hello.</summary>
    private sealed class RecordingHelloKey(WindowsHelloKeyPresence presence) : IWindowsHelloKey
    {
        private WindowsHelloKeyPresence _presence = presence;

        internal string? Reason { get; init; }

        internal string? DeleteFails { get; init; }

        internal int Deletes { get; private set; }

        public WindowsHelloKeyReading Read() => new(_presence, _presence == WindowsHelloKeyPresence.Unknown ? Reason : null);

        public string? Delete()
        {
            Deletes++;

            if (DeleteFails is null)
            {
                _presence = WindowsHelloKeyPresence.Absent;
            }

            return DeleteFails;
        }
    }

    /// <summary>Touch ID keys that answer as the test decided and count their deletes, so no test reaches the keychain.</summary>
    private sealed class RecordingTouchIdKeys : ITouchIdKeys
    {
        internal bool Held { get; set; }

        internal string? Unreadable { get; init; }

        internal string? DeleteFails { get; init; }

        internal int Deletes { get; private set; }

        public bool Any(out string? reason)
        {
            reason = Unreadable;
            return Unreadable is null && Held;
        }

        public string? DeleteAll()
        {
            Deletes++;
            Held = DeleteFails is not null;
            return DeleteFails;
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
