using System.Text;
using System.Text.Json.Nodes;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Linking;
using Keypaste.Core.Processes;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>
/// One AI tool's part of the Connect sheet: the plan it describes when it opens, what its action runs, and what the check
/// keeps. Each tool is registered under its own id, offering run and every item.
/// </summary>
/// <remarks>
/// Tool commands go to a recording runner, the tool's command and files are under the fixture's directory, the
/// AppImage's link is a fake, and the check goes to a scripted bridge, so no test reaches a real tool's configuration
/// or links anything. The session's home is the machine home's <c>.keypaste</c> unless a test says otherwise. The real
/// bridge and the real prompt window are <c>Keypaste.Processes.Tests.ConnectClientTests</c>.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ConnectClientViewModelTests : IDisposable
{
    private const string _secret = "released-value-the-screen-must-never-hold";

    private const string _image = "/home/person/Applications/keypaste.AppImage";

    private const string _holdingKeypaste = """{"mcpServers": {"keypaste": {"command": "k"}}}""";

    private const UnixFileMode _executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private static readonly McpServerCommand _server = new(Path.Combine(Path.GetTempPath(), "keypaste"), [McpServerLocator.BridgeArgument]);

    private readonly TempVault _fixture = new();
    private readonly List<AppVaultSession> _sessions = [];
    private readonly RecordingRunner _runner;
    private readonly List<ScriptedBridge> _bridges = [];

    public ConnectClientViewModelTests()
    {
        _runner = new RecordingRunner(Plant("claude"), Plant("gemini"));
    }

    private string UserHome => Path.Combine(_fixture.Home, "user");

    private string DefaultHome => Path.Combine(UserHome, ".keypaste");

    private string Bin => Path.Combine(_fixture.Home, "bin");

    private McpClientMachine Machine
    {
        get
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["HOME"] = UserHome,
                ["USERPROFILE"] = UserHome,
                ["APPDATA"] = Path.Combine(UserHome, "AppData", "Roaming"),
                ["PATH"] = Bin,
            };

            return McpClientMachine.From(name => variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ConnectClientViewModel Model(
        string tool = "claude-code",
        bool removes = false,
        Func<McpBridgeTargetResult>? findServer = null,
        string? home = null,
        string? approver = null,
        Action? ran = null,
        ClipboardCountdown? clipboard = null,
        IWebLauncher? web = null,
        IReadOnlyList<string>? accountVaults = null,
        bool offersSetupPrompt = false,
        McpVaultReach? current = null,
        bool changesReach = false,
        Action<string>? saved = null,
        string? narrower = null,
        Func<McpServerRegistration, McpConnectionCheck?>? check = null,
        params string[] listed) =>
        new(
            Unlocked(home ?? DefaultHome),
            new ClientConnector(
                _runner,
                Machine,
                approver,
                findServer ?? Serving(_server),
                check ?? (_ =>
                {
                    var bridge = new ScriptedBridge(listed.Length == 0 ? ["env/ci/DEPLOY_KEY"] : listed);
                    _bridges.Add(bridge);
                    return bridge.Check();
                })),
            McpClientCatalog.Find(tool)!,
            removes,
            ran,
            clipboard,
            web,
            accountVaults,
            offersSetupPrompt,
            current,
            changesReach,
            saved,
            narrower);

    private static Func<McpBridgeTargetResult> Serving(McpServerCommand server) =>
        () => new McpBridgeTargetResult(new McpBridgeTarget(server, Link: null, Note: null), Error: null);

    private static Func<McpBridgeTargetResult> Through(ICliLink link) =>
        () => McpBridgeTargetResult.ForDesktop("/tmp/.mount_keypaste/usr/bin", new McpAppImage(_image, link), pathVariable: null);

    private AppVaultSession Unlocked(string home)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home);
        _sessions.Add(session);

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_fixture.Path_, master.Value));
        return session;
    }

    private static McpServerRegistration Expected(string label) =>
        Registration(_server, McpServerPins.EveryVault, label);

    private static McpServerRegistration Registration(McpServerCommand server, McpServerPins pins, string label)
    {
        Assert.True(McpServerRegistration.TryCreate(server, pins, label, [], out var registration, out var error), error);
        return registration;
    }

    private string Plan(string id, McpServerRegistration registration)
    {
        var client = McpClientCatalog.Find(id)!;
        Assert.True(McpClientSetup.TryConnect(client, McpClientSetup.Detect(client, Machine, _runner), registration, link: null, out var plan, out var error), error);
        return plan.Display;
    }

    private string Plant(string command)
    {
        Directory.CreateDirectory(Bin);
        var path = Path.Combine(Bin, OperatingSystem.IsWindows() ? command + ".exe" : command);
        File.WriteAllText(path, "#!/bin/sh\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, _executable);
        }

        return path;
    }

    private string Seed(string relative, string text)
    {
        var path = Path.Combine(UserHome, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A new connection reaches every vault of the local account, read each time the tool starts keypaste, so it names none.</summary>
    [Fact]
    public async Task A_new_connection_reaches_all_vaults_with_one_flag_and_names_none()
    {
        Assert.Equal(Core.Settings.ChooseOutcome.Chosen, Core.Settings.ChosenVault.Choose(DefaultHome, _fixture.Path_, onlyIfNone: false));
        using var model = Model();

        await model.PreviewAsync();

        Assert.True(model.OffersAllVaults);
        Assert.True(model.ReachesAll);
        Assert.Empty(model.AllVaultsUnavailable);
        Assert.Equal(Plan("claude-code", Expected("claude-code")), model.Preview);

        await model.ConfirmCommand.PressAsync();
        Assert.Contains(_runner.Changes, change => change.Contains(" mcp --all-vaults --client-label", StringComparison.Ordinal));
        Assert.DoesNotContain(_runner.Changes, change => change.Contains("--vault", StringComparison.Ordinal));
        Assert.True(model.Registered!.AllVaults);
        Assert.StartsWith("Connected Claude Code to all your vaults.", model.Message, StringComparison.Ordinal);
    }

    /// <summary>Connecting a tool whose registration an earlier setup narrowed with --expose says, beside the action, that it becomes every item; disconnecting says nothing of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connect_says_a_narrower_expose_is_replaced_and_disconnect_does_not(bool removes)
    {
        var narrower = McpClientSetup.NarrowerExposure(new McpEntryLaunch("keypaste", ["mcp", "--client-label", "claude-code", "--expose", "work/**"]));
        using var model = Model(removes: removes, narrower: narrower);

        await model.PreviewAsync();

        Assert.Equal("work/**", narrower);
        const string Replaced = "This tool's narrower --expose work/** is replaced with **, so its agent will see every item's title, group, tags and website; use Block on Every agent to keep kinds of values from it.";

        if (removes)
        {
            Assert.DoesNotContain("--expose", model.ActionNote, StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith(Replaced, model.ActionNote, StringComparison.Ordinal);
            // Said on the sheet before Connect is pressed, not only in a tip.
            Assert.True(model.ShowsActionNote);
        }
    }

    /// <summary>All vaults leads; Only these offers the vault in view, chosen, and each other vault the account holds, and each chosen is pinned.</summary>
    [Fact]
    public async Task Connect_offers_the_accounts_other_vaults_and_writes_each_one_chosen()
    {
        var acme = Path.Combine(_fixture.Home, "Acme.kdbx");
        using var model = Model(accountVaults: [_fixture.Path_, acme]);

        await model.PreviewAsync();

        Assert.True(model.ChoosesVaults);
        Assert.Equal([(_fixture.Path_, true), (acme, false)], model.Vaults.Select(vault => (vault.Path, vault.IsChosen)));
        Assert.Equal(Plan("claude-code", Expected("claude-code")), model.Preview);

        model.ReachesOnlyThese = true;
        await model.Choosing;
        Assert.Equal(Plan("claude-code", Registration(_server, new McpServerPins([_fixture.Path_], null, null), "claude-code")), model.Preview);

        model.Vaults[1].IsChosen = true;
        await model.Choosing;

        Assert.Equal(Plan("claude-code", Registration(_server, new McpServerPins([_fixture.Path_, acme], null, null), "claude-code")), model.Preview);

        await model.ConfirmCommand.PressAsync();

        Assert.Equal([_fixture.Path_, acme], model.Registered!.VaultPaths);
        Assert.Contains($"--vault {_fixture.Path_} --vault {acme} --client-label", _runner.Changes[^1], StringComparison.Ordinal);
        Assert.StartsWith("Connected Claude Code to these vaults.", model.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Reaches row's menu: from All vaults one vault is that vault alone; among the vaults ticked a vault ticks or unticks; with none left
    /// nothing runs and the row stays to tick one again; All vaults brings every vault back (A51).
    /// </summary>
    [Fact]
    public async Task The_Reaches_menu_chooses_exactly_the_vaults_ticked()
    {
        var acme = Path.Combine(_fixture.Home, "Acme.kdbx");
        using var model = Model(accountVaults: [_fixture.Path_, acme]);
        await model.PreviewAsync();

        Assert.True(model.ChoosesReach);
        Assert.Equal(("All vaults", true), (model.ReachMenu[0].Name, model.ReachMenu[0].IsChosen));
        Assert.Equal("All vaults", model.ReachWords);

        model.ChooseReachCommand.Execute(model.Vaults[1]);
        await model.Choosing;
        Assert.Equal([(_fixture.Path_, false), (acme, true)], model.Vaults.Select(vault => (vault.Path, vault.IsChosen)));
        Assert.Equal("Acme", model.ReachWords);
        Assert.Equal(Plan("claude-code", Registration(_server, new McpServerPins([acme], null, null), "claude-code")), model.Preview);

        model.ChooseReachCommand.Execute(model.Vaults[0]);
        await model.Choosing;
        Assert.Equal(Plan("claude-code", Registration(_server, new McpServerPins([_fixture.Path_, acme], null, null), "claude-code")), model.Preview);

        model.ChooseReachCommand.Execute(model.Vaults[0]);
        await model.Choosing;
        model.ChooseReachCommand.Execute(model.Vaults[1]);
        await model.Choosing;
        Assert.False(model.HasPlan);
        Assert.False(model.IsReady);
        Assert.True(model.ShowsReach);
        Assert.Equal("Choose a vault Claude Code may reach.", model.Message);

        model.ChooseReachCommand.Execute(null);
        await model.Choosing;
        Assert.True(model.ReachesAll);
        Assert.Equal(Plan("claude-code", Expected("claude-code")), model.Preview);
        Assert.Empty(_runner.Changes);
    }

    /// <summary>After a connection whose check fails, Connect again composes the plan anew and shows it; only Connect runs it.</summary>
    [Fact]
    public async Task Connect_again_shows_the_plan_anew_and_runs_nothing_until_Connect()
    {
        using var model = Model(check: _ => null);
        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();
        await model.Checking;
        var ran = _runner.Changes.Count;

        Assert.True(model.HasFailure);
        Assert.False(model.IsReady);

        await model.ConnectAgainCommand.PressAsync();

        Assert.True(model.IsReady);
        Assert.True(model.HasPlan);
        Assert.Null(model.Registered);
        Assert.Equal(Plan("claude-code", Expected("claude-code")), model.Preview);
        Assert.Equal(ran, _runner.Changes.Count);

        await model.ConfirmCommand.PressAsync();

        Assert.True(_runner.Changes.Count > ran);
    }

    /// <summary>A change of a connected tool's vaults says what Save changes, its narrower reach replaced included, before Save is pressed.</summary>
    [Fact]
    public async Task Changing_a_tools_vaults_says_what_Save_changes_before_it_is_pressed()
    {
        var narrower = McpClientSetup.NarrowerExposure(new McpEntryLaunch("keypaste", ["mcp", "--client-label", "claude-code", "--expose", "work/**"]));
        using var model = Model(accountVaults: [_fixture.Path_], current: McpVaultReach.Everything, changesReach: true, narrower: narrower);
        await model.PreviewAsync();

        Assert.True(model.HasPlan, model.Message);
        Assert.True(model.ShowsActionNote);
        Assert.Contains("--expose work/** is replaced with **", model.ActionNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_vault_chosen_nothing_is_offered_to_run()
    {
        using var model = Model(accountVaults: [_fixture.Path_, Path.Combine(_fixture.Home, "Acme.kdbx")]);
        await model.PreviewAsync();

        // Off the UI thread an earlier choice's plan can land after a later one's, so each is composed before the next.
        model.ReachesOnlyThese = true;
        await model.Choosing;
        model.Vaults[0].IsChosen = false;
        await model.Choosing;

        Assert.False(model.HasPlan);
        Assert.False(model.ConfirmCommand.CanExecute(null));
        Assert.Equal("Choose a vault Claude Code may reach.", model.Message);
    }

    /// <summary>Several vaults' pipes are named by keypaste's home, which a tool may start the bridge without, so another home connects one.</summary>
    [Fact]
    public async Task Under_another_home_several_vaults_are_refused_and_one_is_offered()
    {
        using var model = Model(home: _fixture.Home, accountVaults: [_fixture.Path_, Path.Combine(_fixture.Home, "Acme.kdbx")]);
        await model.PreviewAsync();

        // All vaults is shown unavailable, saying why, rather than falling back unseen.
        Assert.False(model.OffersAllVaults);
        Assert.False(model.ReachesAll);
        Assert.Equal("All vaults works only while keypaste uses its usual home and pipes, so Claude Code can reach only the vaults ticked.", model.AllVaultsUnavailable);
        Assert.True(model.HasPlan);
        model.ReachesAll = true;
        Assert.False(model.ReachesAll);
        await model.Choosing;

        model.Vaults[1].IsChosen = true;
        await model.Choosing;

        Assert.False(model.HasPlan);
        Assert.Equal("Claude Code can reach several vaults only while keypaste uses its usual home and pipes. Choose one vault.", model.Message);
    }

    [Fact]
    public async Task With_one_vault_in_the_account_no_choice_is_offered()
    {
        using var model = Model(accountVaults: [_fixture.Path_]);

        await model.PreviewAsync();

        Assert.False(model.ChoosesVaults);
        Assert.Single(model.Vaults);
    }

    /// <summary>Under another home a single vault is pinned as before, the log and pipe with it, since All vaults can't be found there.</summary>
    [Fact]
    public async Task Under_another_home_one_vault_is_pinned_and_all_vaults_says_why_not()
    {
        using var model = Model(home: _fixture.Home);

        await model.PreviewAsync();

        Assert.False(model.ChoosesVaults);
        Assert.False(model.ReachesAll);
        Assert.Contains("--vault", model.Preview, StringComparison.Ordinal);
        Assert.DoesNotContain("--all-vaults", model.Preview, StringComparison.Ordinal);
    }

    /// <summary>A connection made before All vaults pins its vaults, and Change… opens on Only these with exactly those ticked.</summary>
    [Fact]
    public async Task An_existing_pinned_connection_reads_as_only_these_with_its_vaults_ticked()
    {
        var acme = Path.Combine(_fixture.Home, "Acme.kdbx");
        var gone = Path.Combine(_fixture.Home, "Gone.kdbx");
        var current = McpVaultReach.Of(["mcp", "--vault", acme, "--vault", gone, "--client-label", "cursor"], chosenVault: null);
        Seed(Path.Combine(".cursor", "mcp.json"), """{"mcpServers": {}}""");
        using var model = Model("cursor", accountVaults: [_fixture.Path_, acme], current: current, changesReach: true);

        await model.PreviewAsync();

        Assert.Equal("Vaults Cursor can reach", model.Title);
        Assert.True(model.ChoosesVaults);
        Assert.False(model.ReachesAll);
        Assert.True(model.ReachesOnlyThese);
        Assert.Equal([(_fixture.Path_, false), (acme, true), (gone, true)], model.Vaults.Select(vault => (vault.Path, vault.IsChosen)));
        Assert.Equal("Save", model.ActionLabel);
        Assert.False(model.ShowsConfig);
        Assert.False(model.OffersInstallLink);
        Assert.Equal(Plan("cursor", Registration(_server, new McpServerPins([acme, gone], null, null), "cursor")), model.Preview);
    }

    /// <summary>A connection of all vaults opens on All vaults, and even one vault is a choice there, since All vaults covers those added later.</summary>
    [Fact]
    public async Task Change_opens_on_all_vaults_for_a_tool_reaching_them_even_with_one_vault()
    {
        using var model = Model("cursor", accountVaults: [_fixture.Path_], current: McpVaultReach.Everything, changesReach: true);

        await model.PreviewAsync();

        Assert.True(model.ChoosesVaults);
        Assert.True(model.ReachesAll);
        Assert.Equal([(_fixture.Path_, true)], model.Vaults.Select(vault => (vault.Path, vault.IsChosen)));
    }

    /// <summary>Save rewrites only keypaste's entry in the tool's file, as Connect does, keeping the first original, and says what it did.</summary>
    [Fact]
    public async Task Save_rewrites_the_tools_registration_keeping_its_backup_and_says_so()
    {
        var acme = Path.Combine(_fixture.Home, "Acme.kdbx");
        var pinned = Registration(_server, new McpServerPins([acme], null, null), "cursor");
        var seed = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["other"] = new JsonObject { ["command"] = "other" },
                ["keypaste"] = pinned.FileEntry(typed: false),
            },
        }.ToJsonString();
        var file = Seed(Path.Combine(".cursor", "mcp.json"), seed);
        var backup = McpConfigFile.BackupPath(file);
        string? said = null;
        var ran = 0;
        var current = McpVaultReach.Of([.. pinned.CommandLine().Skip(1)], chosenVault: null);
        using var model = Model("cursor", ran: () => ran++, accountVaults: [_fixture.Path_, acme], current: current, changesReach: true, saved: message => said = message);

        await model.PreviewAsync();
        Assert.Equal(seed, File.ReadAllText(file));
        Assert.Equal($"Save edits {Path.Combine("~", ".cursor", "mcp.json")} and keeps a backup.", model.ActionNote);

        model.ReachesAll = true;
        await model.Choosing;
        await model.ConfirmCommand.PressAsync();

        var entry = JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!;
        Assert.Equal(Expected("cursor").FileEntry(typed: false).ToJsonString(), entry["keypaste"]!.ToJsonString());
        Assert.Equal("other", (string?)entry["other"]!["command"]);
        Assert.Equal(seed, File.ReadAllText(backup));
        Assert.Equal("Saved. Cursor can reach all your vaults. Restart Cursor to load it.", said);
        Assert.Equal(1, ran);
        Assert.False(model.IsChecking);
        Assert.Empty(_bridges);
    }

    /// <summary>Only these pins exactly the vaults ticked, as Connect always has, over a registration of all vaults.</summary>
    [Fact]
    public async Task Save_of_only_these_pins_exactly_the_vaults_ticked()
    {
        var acme = Path.Combine(_fixture.Home, "Acme.kdbx");
        var file = Seed(Path.Combine(".cursor", "mcp.json"), new JsonObject
        {
            ["mcpServers"] = new JsonObject { ["keypaste"] = Expected("cursor").FileEntry(typed: false) },
        }.ToJsonString());
        string? said = null;
        using var model = Model("cursor", accountVaults: [_fixture.Path_, acme], current: McpVaultReach.Everything, changesReach: true, saved: message => said = message);

        await model.PreviewAsync();
        model.ReachesOnlyThese = true;
        await model.Choosing;
        model.Vaults[1].IsChosen = true;
        await model.Choosing;
        await model.ConfirmCommand.PressAsync();

        var pinned = Registration(_server, new McpServerPins([_fixture.Path_, acme], null, null), "cursor");
        Assert.Equal(pinned.FileEntry(typed: false).ToJsonString(), JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["keypaste"]!.ToJsonString());
        Assert.Equal($"Saved. Cursor can reach {Path.GetFileNameWithoutExtension(_fixture.Path_)}, Acme. Restart Cursor to load it.", said);
    }

    [Fact]
    public async Task The_pane_shows_the_plan_core_composed_with_the_vault_when_it_opens()
    {
        using var model = Model();

        await model.PreviewAsync();

        Assert.Equal("Connect Claude Code", model.Title);
        Assert.Equal(Plan("claude-code", Expected("claude-code")), model.Preview);
        Assert.Contains("--all-vaults", model.Preview, StringComparison.Ordinal);
        Assert.DoesNotContain("--audit-log", model.Preview, StringComparison.Ordinal);
        Assert.DoesNotContain("--approver", model.Preview, StringComparison.Ordinal);
        Assert.Empty(_runner.Changes);
        Assert.True(model.ConfirmCommand.CanExecute(null));
        Assert.False(model.HasCheckMessage);
        Assert.Contains("\"--client-label\", \"claude-code\"", model.ConfigText, StringComparison.Ordinal);
    }

    /// <summary>The owner holds the agent to its settings, which follow the tool's id, so the tool is registered under it offering run and reaching every item.</summary>
    [Fact]
    public async Task The_tool_is_registered_under_its_own_id_offering_run_with_every_item_in_reach()
    {
        using var model = Model();

        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();

        var registered = model.Registered!;
        Assert.EndsWith("--client-label claude-code --allow-run --expose **", _runner.Changes[^1], StringComparison.Ordinal);
        Assert.Equal([McpServerRegistration.WideExposure], registered.Expose);
        Assert.Equal(["--allow-run", "--expose", "**"], registered.CommandLine().TakeLast(3));
    }

    [Fact]
    public async Task Under_another_home_the_vault_the_log_and_the_apps_own_pipe_are_pinned()
    {
        using var model = Model(home: _fixture.Home);
        var session = _sessions[^1];

        await model.PreviewAsync();

        var pins = new McpServerPins(
            [_fixture.Path_],
            KeypasteHome.AuditPath(_fixture.Home),
            Core.Ipc.ApproverEndpoint.Resolve(null, null, session.Identity));
        Assert.Equal(Plan("claude-code", Registration(_server, pins, "claude-code")), model.Preview);
        Assert.Contains($"--audit-log {pins.AuditLogPath} --approver", model.Preview, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_set_approver_is_pinned_beside_the_vault()
    {
        Assert.Equal(Core.Settings.ChooseOutcome.Chosen, Core.Settings.ChosenVault.Choose(DefaultHome, _fixture.Path_, onlyIfNone: false));
        using var model = Model(approver: "keypaste-connect-test");

        await model.PreviewAsync();

        Assert.Equal(Plan("claude-code", Registration(_server, new McpServerPins([_fixture.Path_], AuditLogPath: null, "keypaste-connect-test"), "claude-code")), model.Preview);
        Assert.DoesNotContain("--audit-log", model.Preview, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Running_it_runs_exactly_the_commands_shown_and_says_it_ran()
    {
        var ran = 0;
        using var model = Model(ran: () => ran++);

        await model.PreviewAsync();
        var shown = model.Preview;
        Assert.Equal("Connect Claude Code runs Claude Code's own command.", model.ActionNote);
        Assert.Equal(("keypaste runs this command", string.Empty, shown, true), (model.AddsHeading, model.AddsPlace, model.AddedLines, model.AddsCommand));
        Assert.Equal("Connect Claude Code", model.ActionLabel);
        await model.ConfirmCommand.PressAsync();

        Assert.Equal(shown, string.Join('\n', _runner.Changes));
        Assert.Contains("--client-label claude-code", shown, StringComparison.Ordinal);
        Assert.StartsWith("Connected Claude Code to all your vaults.", model.Message, StringComparison.Ordinal);
        Assert.Equal("claude-code", model.Registered!.ClientLabel);
        Assert.Equal(1, ran);
        Assert.False(model.IsBusy);
        Assert.False(model.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_client_that_is_not_installed_is_said_to_be_and_nothing_is_offered()
    {
        using var model = Model("codex");

        await model.PreviewAsync();

        Assert.Equal("Codex is not installed here: `codex` could not be started. Install it, then connect it.", model.Message);
        Assert.False(model.HasPlan);
        Assert.False(model.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task Gemini_cli_is_said_to_start_keypaste_only_in_folders_the_person_trusted()
    {
        const string trusted = "Gemini CLI starts keypaste only in folders you have trusted.";
        using var model = Model("gemini-cli");

        await model.PreviewAsync();

        Assert.Equal(Plan("gemini-cli", Expected("gemini-cli")), model.Preview);
        Assert.EndsWith(trusted, model.ActionTip, StringComparison.Ordinal);

        await model.ConfirmCommand.PressAsync();

        Assert.EndsWith(trusted, model.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_client_configured_by_file_is_shown_the_edit_of_its_own_entry_which_runs_only_on_run_it()
    {
        const string seed = """{"mcpServers": {"other": {"command": "other"}}, "theme": "dark"}""";
        var file = Seed(Path.Combine(".cursor", "mcp.json"), seed);
        var backup = McpConfigFile.BackupPath(file);
        using var model = Model("cursor");

        await model.PreviewAsync();

        Assert.Equal(Plan("cursor", Expected("cursor")), model.Preview);
        Assert.EndsWith($"; keeps the original as {backup}", model.Preview, StringComparison.Ordinal);
        var shown = Path.Combine("~", ".cursor", "mcp.json");
        Assert.Equal($"Connect Cursor edits {shown} and keeps a backup.", model.ActionNote);
        Assert.Equal($"Goes in {shown}", model.ConfigPlace);
        // The sheet shows exactly the lines the edit adds to the tool's servers, each marked +, and the file they go in (A51).
        var entry = Expected("cursor").FileEntry(typed: false);
        Assert.Equal(("keypaste adds these lines", shown), (model.AddsHeading, model.AddsPlace));
        Assert.Equal($"+ \"mcpServers\": {{\n+   \"keypaste\": {ConnectSheetViewModel.OneLine(entry)}\n+ }}", model.AddedLines);
        Assert.True(model.IsReady);
        Assert.Contains($"Changes only keypaste's part of {file}, and keeps the first original as {backup}.", model.ActionTip, StringComparison.Ordinal);
        Assert.Equal(seed, File.ReadAllText(file));

        await model.ConfirmCommand.PressAsync();

        Assert.Equal("Connected Cursor to all your vaults. Restart Cursor to load it.", model.Message);
        Assert.Equal("keypaste kept a copy of the file as it was, beside it.", model.KeptCopy);
        Assert.False(model.IsReady);
        Assert.Equal(Expected("cursor").FileEntry(typed: false).ToJsonString(), JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["keypaste"]!.ToJsonString());
        Assert.Equal("other", (string?)JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["other"]!["command"]);
        Assert.Equal(seed, File.ReadAllText(backup));
        Assert.Equal("cursor", model.Registered!.ClientLabel);
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task Removing_previews_and_then_runs_the_clients_own_removal()
    {
        Seed(".claude.json", _holdingKeypaste);
        using var model = Model(removes: true);

        await model.PreviewAsync();
        Assert.Equal("Disconnect Claude Code?", model.Title);
        Assert.Equal("Disconnect Claude Code", model.ActionLabel);
        Assert.Equal("claude mcp remove --scope user keypaste", model.Preview);
        Assert.True(model.ConfirmsRemoval);
        Assert.Equal(("keypaste runs this command", string.Empty, "claude mcp remove --scope user keypaste"), (model.RemovalHeading, model.RemovalPlace, model.RemovedLines));
        Assert.Empty(_runner.Changes);

        await model.ConfirmCommand.PressAsync();

        Assert.False(model.ConfirmsRemoval);

        Assert.Equal(["claude mcp remove --scope user keypaste"], _runner.Changes);
        Assert.StartsWith("Disconnected.", model.Message, StringComparison.Ordinal);
        Assert.Null(model.Registered);
    }

    [Fact]
    public async Task A_client_holding_no_keypaste_entry_is_not_connected_and_nothing_is_offered()
    {
        using var model = Model(removes: true);

        await model.PreviewAsync();

        Assert.Equal("Claude Code is not connected; there is nothing to remove.", model.Message);
        Assert.False(model.HasPlan);
        Assert.False(model.ConfirmCommand.CanExecute(null));
        Assert.Empty(_runner.Changes);
    }

    [Fact]
    public async Task Removing_a_client_configured_by_file_edits_only_its_entry()
    {
        const string seed = """{"mcpServers": {"keypaste": {"command": "k", "args": ["mcp"]}, "other": {"command": "other"}}}""";
        var file = Seed(Path.Combine(".cursor", "mcp.json"), seed);
        var backup = McpConfigFile.BackupPath(file);
        using var model = Model("cursor", removes: true);

        await model.PreviewAsync();

        Assert.Equal($"edit {file}: remove mcpServers.keypaste; keeps the original as {backup}", model.Preview);
        Assert.Equal($"Disconnect Cursor edits {Path.Combine("~", ".cursor", "mcp.json")} and keeps a backup.", model.ActionNote);
        Assert.Equal(("keypaste removes these lines", Path.Combine("~", ".cursor", "mcp.json")), (model.RemovalHeading, model.RemovalPlace));
        Assert.Equal("\"keypaste\": { \"command\": \"k\", \"args\": [\"mcp\"] }", model.RemovedLines);
        Assert.Contains($"Changes only keypaste's part of {file}, and keeps the first original as {backup}.", model.ActionTip, StringComparison.Ordinal);

        await model.ConfirmCommand.PressAsync();

        Assert.Equal("""{"mcpServers": {"other": {"command": "other"}}}""", File.ReadAllText(file));
        Assert.Equal(seed, File.ReadAllText(backup));
        Assert.Equal(
            "Disconnected. Cursor can no longer start keypaste for this vault. Restart Cursor to load it.",
            model.Message);
    }

    /// <summary>
    /// A tool's part names that tool alone in its setup prompt, previewed with <c>--dry-run</c>, and never <c>--yes</c>, which
    /// would connect every tool found without the person.
    /// </summary>
    [Fact]
    public async Task A_tools_setup_prompt_previews_that_tool_alone_and_never_says_yes()
    {
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        using var model = Model(clipboard: countdown, offersSetupPrompt: true);

        await model.CopySetupPromptCommand.PressAsync();

        Assert.True(model.OffersSetupPrompt);
        Assert.Contains("`keypaste setup --tool claude-code --dry-run`", model.SetupPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("`keypaste setup`", model.SetupPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("--yes", model.SetupPrompt, StringComparison.Ordinal);
        Assert.Equal(model.SetupPrompt, clipboard.Content);
        Assert.Empty(_runner.Calls);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void A_tools_setup_prompt_is_offered_only_connecting_while_a_terminal_runs_keypaste(bool removes, bool terminalRunsKeypaste, bool offered)
    {
        using var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var model = Model(removes: removes, clipboard: countdown, offersSetupPrompt: terminalRunsKeypaste);

        Assert.Equal(offered, model.OffersSetupPrompt);
        Assert.Equal(offered, model.CopySetupPromptCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cursor_is_offered_its_link_and_the_entry_to_copy_until_run_it_connects_it()
    {
        var file = Seed(Path.Combine(".cursor", "mcp.json"), "{}");
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        var launcher = new RecordingLauncher();
        using var model = Model("cursor", clipboard: countdown, web: launcher);

        await model.PreviewAsync();

        Assert.True(McpInstallLink.TryCreate(model.Client, Machine.Platform, Expected("cursor"), out var expected, out var error), error);
        Assert.Equal(expected, model.InstallLink);
        Assert.True(model.OffersInstallLink);
        Assert.Equal("Open in Cursor", model.OpenInstallLinkLabel);

        await model.OpenInstallLinkCommand.PressAsync();
        await model.CopyConfigCommand.PressAsync();

        Assert.Equal(expected, Assert.Single(launcher.Opened).AbsoluteUri);
        Assert.Equal(model.ConfigText, clipboard.Content);
        Assert.False(clipboard.ContentWasSetAsASecret);
        Assert.Equal("{}", File.ReadAllText(file));
        Assert.Empty(_runner.Calls);

        await model.ConfirmCommand.PressAsync();

        Assert.StartsWith("Connected Cursor", model.Message, StringComparison.Ordinal);
        Assert.False(model.OffersInstallLink);
        Assert.False(model.OpenInstallLinkCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_file_keypaste_leaves_alone_keeps_the_link_answered()
    {
        const string Unreadable = """{ "mcpServers": [] }""";
        var file = Seed(Path.Combine(".cursor", "mcp.json"), Unreadable);
        using var model = Model("cursor", web: new RecordingLauncher());

        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();

        Assert.EndsWith("nothing was written.", model.Message, StringComparison.Ordinal);
        Assert.Null(model.Registered);
        Assert.True(model.OffersInstallLink);
        Assert.True(model.OpenInstallLinkCommand.CanExecute(null));
        Assert.Equal(Unreadable, File.ReadAllText(file));
    }

    [Fact]
    public async Task A_link_the_system_does_not_open_says_what_to_do_next()
    {
        Seed(Path.Combine(".cursor", "mcp.json"), "{}");
        using var model = Model("cursor", web: new RecordingLauncher(opens: false));

        await model.PreviewAsync();
        await model.OpenInstallLinkCommand.PressAsync();

        Assert.Equal("Your system didn't open Cursor. Copy the entry above into its MCP configuration instead.", model.Message);
    }

    [Fact]
    public async Task A_removal_is_offered_no_link()
    {
        Seed(Path.Combine(".cursor", "mcp.json"), _holdingKeypaste);
        using var model = Model("cursor", removes: true, web: new RecordingLauncher());

        await model.PreviewAsync();

        Assert.True(model.HasPlan);
        Assert.Null(model.InstallLink);
    }

    /// <summary>Inside an AppImage the registration starts a link only its action makes, so a link opened first would start nothing.</summary>
    [Fact]
    public async Task Inside_an_appimage_no_link_is_offered_before_run_it_makes_the_one_it_starts()
    {
        Seed(Path.Combine(".cursor", "mcp.json"), "{}");
        using var model = Model("cursor", findServer: Through(FakeCliLink.At(CliLinkState.Absent)), web: new RecordingLauncher());

        await model.PreviewAsync();

        Assert.True(model.HasPlan);
        Assert.Null(model.InstallLink);
    }

    [Fact]
    public async Task Inside_an_appimage_a_refused_edit_offers_the_link_run_it_made_good()
    {
        const string Unreadable = """{ "mcpServers": [] }""";
        var file = Seed(Path.Combine(".cursor", "mcp.json"), Unreadable);
        var link = FakeCliLink.At(CliLinkState.Absent);
        using var model = Model("cursor", findServer: Through(link), web: new RecordingLauncher());

        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();

        Assert.Equal(1, link.Links);
        Assert.EndsWith("nothing was written.", model.Message, StringComparison.Ordinal);
        Assert.Null(model.Registered);
        Assert.True(model.OffersInstallLink);
        Assert.StartsWith("cursor://anysphere.cursor-deeplink/mcp/install?name=keypaste&config=", model.InstallLink, StringComparison.Ordinal);
        Assert.Equal(Unreadable, File.ReadAllText(file));
    }

    [Fact]
    public async Task A_refusal_is_reported_in_the_clients_words_and_leaves_nothing_to_check()
    {
        _runner.Refusal = "that scope is not writable here";
        using var model = Model();

        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();

        Assert.Equal("Claude Code refused: that scope is not writable here", model.Message);
        Assert.False(model.HasCheckMessage);
        Assert.Empty(_bridges);
    }

    [Fact]
    public async Task A_failed_removal_is_reported_in_the_clients_words()
    {
        Seed(".claude.json", _holdingKeypaste);
        _runner.Refusal = "No MCP server found with name: keypaste";
        _runner.Refuses = "remove";
        using var model = Model(removes: true);

        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();

        Assert.Equal("Claude Code refused: No MCP server found with name: keypaste", model.Message);
    }

    [Fact]
    public async Task Without_a_bridge_to_start_there_is_nothing_to_connect()
    {
        using var model = Model(findServer: () => new McpBridgeTargetResult(Target: null, "keypaste was not found in the test's directory and on PATH, so there is nothing an AI tool could start"));

        await model.PreviewAsync();

        Assert.Equal("keypaste was not found in the test's directory and on PATH, so there is nothing an AI tool could start.", model.Message);
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task A_link_path_holding_another_program_beside_an_existing_backup_is_refused_before_anything_is_shown()
    {
        var link = FakeCliLink.At(CliLinkState.Foreign, backupExists: true);
        using var model = Model(findServer: Through(link));

        await model.PreviewAsync();

        Assert.Equal(
            $"{link.LinkPath} is another program, and {link.BackupPath} already exists, which keypaste never overwrites. "
                + $"Move or delete it to replace {link.LinkPath}. Nothing was changed.",
            model.Message);
        Assert.False(model.HasPlan);
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task Inside_an_appimage_the_link_is_created_first_as_a_step_shown_with_the_rest()
    {
        var link = FakeCliLink.At(CliLinkState.Absent);
        using var model = Model(findServer: Through(link));

        await model.PreviewAsync();

        var server = new McpServerCommand(link.LinkPath, [McpServerLocator.BridgeArgument]);
        Assert.Equal(
            $"create {link.LinkPath}, a script that starts {_image} cli\n" + Plan("claude-code", Registration(server, McpServerPins.EveryVault, "claude-code")),
            model.Preview);
        Assert.Contains($"It first creates {link.LinkPath}, which starts this AppImage.", model.ActionTip, StringComparison.Ordinal);
        Assert.Equal(0, link.Links);

        await model.ConfirmCommand.PressAsync();

        Assert.Equal(1, link.Links);
        Assert.Equal(2, _runner.Changes.Count);
        Assert.StartsWith("Connected Claude Code", model.Message, StringComparison.Ordinal);
        Assert.Equal(link.LinkPath, model.Registered!.Server.Path);
    }

    [Fact]
    public async Task Inside_an_appimage_a_file_keypaste_did_not_write_is_replaced_only_on_run_it()
    {
        var link = FakeCliLink.At(CliLinkState.Foreign);
        using var model = Model(findServer: Through(link));

        await model.PreviewAsync();

        Assert.StartsWith(
            $"replace {link.LinkPath}, which is another program, with a script that starts {_image} cli; the old file is kept as {link.BackupPath}\n",
            model.Preview,
            StringComparison.Ordinal);
        Assert.Contains($"It first replaces {link.LinkPath}, which is another program, keeping it as {link.BackupPath}.", model.ActionTip, StringComparison.Ordinal);
        Assert.Equal(0, link.Replaces);

        await model.ConfirmCommand.PressAsync();

        Assert.Equal((0, 1), (link.Links, link.Replaces));
        Assert.StartsWith("Connected Claude Code", model.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_link_that_is_not_made_registers_nothing()
    {
        var link = FakeCliLink.At(CliLinkState.Absent, answer: new CliLinkResult(CliLinkOutcome.Failed, Reason: "Permission denied"));
        using var model = Model(findServer: Through(link));

        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();

        Assert.Equal($"keypaste could not create {link.LinkPath}: Permission denied. Nothing else was changed. Correct that, then try again.", model.Message);
        Assert.Empty(_runner.Changes);
        Assert.Null(model.Registered);
        Assert.Empty(_bridges);
    }

    /// <summary>Once connected the check lists through the bridge the tool would start, asks for no value, and says so in one line.</summary>
    [Fact]
    public async Task Once_connected_the_check_lists_as_the_tool_would_and_asks_for_nothing()
    {
        using var model = await ConnectedAsync("env/ci/DEPLOY_KEY", "env/ci/OTHER");

        var bridge = Assert.Single(_bridges);
        Assert.Null(bridge.AskedFor);
        Assert.Equal("Claude Code can reach keypaste.", model.CheckMessage);
        Assert.True(model.Reaches);
        Assert.False(model.IsChecking);
        await bridge.Serving.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.True(bridge.Ended);
    }

    [Fact]
    public async Task The_scripted_bridge_answers_within_the_checks_own_call()
    {
        using var bridge = new ScriptedBridge(["env/ci/DEPLOY_KEY"]);
        await using var check = bridge.Check();

        var listing = check.ListAsync(Token);

        Assert.True(listing.IsCompleted, "the scripted listing did not finish inside ListAsync");
        var listed = await listing;
        Assert.Null(listed.Problem);
        Assert.Equal("env/ci/DEPLOY_KEY", Assert.Single(listed.Entries).Name);
    }

    private async Task<ConnectClientViewModel> ConnectedAsync(params string[] listed)
    {
        var model = Model(listed: listed);
        await model.PreviewAsync();
        await model.ConfirmCommand.PressAsync();
        Assert.NotNull(model.Registered);
        return model;
    }

    public void Dispose()
    {
        foreach (var bridge in _bridges)
        {
            bridge.Dispose();
        }

        foreach (var session in _sessions)
        {
            session.Dispose();
        }

        _fixture.Dispose();
    }

    /// <summary>Records each address the pane asks the platform to open, and answers as the platform would.</summary>
    private sealed class RecordingLauncher(bool opens = true) : IWebLauncher
    {
        internal List<Uri> Opened { get; } = [];

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(opens);
        }
    }

    /// <summary>Records every client command except the installed probe, each by its bare command as the preview shows it.</summary>
    private sealed class RecordingRunner(params string[] installed) : IProcessRunner
    {
        internal List<string> Calls { get; } = [];

        internal List<string> Changes => [.. Calls.Where(call => !call.EndsWith(" --version", StringComparison.Ordinal))];

        internal string? Refusal { get; set; }

        /// <summary>The <c>mcp</c> verb that <see cref="Refusal"/> answers.</summary>
        internal string Refuses { get; set; } = "add";

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Calls.Add(new McpClientCommand(new McpClientProgram(fileName, []), Path.GetFileNameWithoutExtension(fileName), arguments, MayFail: false).Display);

            if (!installed.Contains(fileName))
            {
                return new ProcessResult(ToolFound: false, ExitCode: -1, string.Empty, string.Empty);
            }

            return Refusal is { } refusal && arguments is not ["--version"] && arguments[1] == Refuses
                ? new ProcessResult(ToolFound: true, ExitCode: 1, string.Empty, refusal)
                : new ProcessResult(ToolFound: true, ExitCode: 0, string.Empty, string.Empty);
        }
    }

    /// <summary>A bridge that lists what it is given and approves every request, inside the write that asks.</summary>
    private sealed class ScriptedBridge : IDisposable
    {
        private readonly ScriptedBridgeChannels _channels = new();
        private readonly string[] _listed;

        internal ScriptedBridge(string[] listed)
        {
            _listed = listed;
            Serving = ServeAsync();
        }

        internal Task Serving { get; }

        internal string? AskedFor { get; private set; }

        internal bool Ended { get; private set; }

        internal McpConnectionCheck Check() => _channels.Check();

        private async Task ServeAsync()
        {
            using var reader = new StreamReader(_channels.BridgeReads, new UTF8Encoding(false));
            using var writer = new StreamWriter(_channels.BridgeWrites, new UTF8Encoding(false)) { AutoFlush = true };

            while (await reader.ReadLineAsync() is { } line)
            {
                var message = JsonNode.Parse(line)!;
                if (message["id"] is not { } id)
                {
                    continue;
                }

                var tool = (string?)message["params"]?["name"];
                if (tool == "request_credential")
                {
                    AskedFor = (string?)message["params"]!["arguments"]!["entry"];
                }

                JsonObject result = tool switch
                {
                    "list_entry_names" => new JsonObject
                    {
                        ["structuredContent"] = new JsonObject
                        {
                            ["entries"] = new JsonArray([.. _listed.Select((name, i) => (JsonNode)new JsonObject
                            {
                                ["handle"] = $"k1_{i}",
                                ["group"] = name[..name.LastIndexOf('/')],
                                ["name"] = name[(name.LastIndexOf('/') + 1)..],
                                ["fields"] = new JsonArray(new JsonObject { ["name"] = "password", ["type"] = "secret", ["release"] = "value" }),
                                ["tags"] = new JsonArray(),
                            })]),
                        },
                    },
                    "request_credential" => new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = _secret }),
                        ["structuredContent"] = new JsonObject { ["value"] = _secret },
                    },
                    _ => new JsonObject(),
                };

                await writer.WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }.ToJsonString());
            }

            Ended = true;
        }

        public void Dispose()
        {
            _channels.ToBridge.Dispose();
            Serving.Wait(TimeSpan.FromSeconds(10));
            _channels.Dispose();
        }
    }
}
