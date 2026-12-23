using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Vaults;

/// <summary>What the lock screen says about the vault it shows, and the file an in-place import hands it.</summary>
[Trait("Level", "Integration")]
public sealed class LockScreenTests : IDisposable
{
    private readonly TempVault _vault = new();

    public void Dispose() => _vault.Dispose();

    [Theory]
    [InlineData(nameof(VaultLockReason.Idle), "Locked at 14:32 · idle 5 minutes")]
    [InlineData(nameof(VaultLockReason.Manual), "Locked at 14:32 · by you")]
    [InlineData(nameof(VaultLockReason.Minimized), "Locked at 14:32 · window minimized")]
    [InlineData(nameof(VaultLockReason.Slept), "Locked at 14:32 · computer slept")]
    [InlineData(nameof(VaultLockReason.ScreenLocked), "Locked at 14:32 · screen locked")]
    [InlineData(nameof(VaultLockReason.Requested), "Locked at 14:32 · from the terminal")]
    [InlineData(nameof(VaultLockReason.AccessChanged), "")]
    [InlineData(nameof(VaultLockReason.Replaced), "")]
    public void The_note_says_why_it_locked(string reason, string expected) =>
        Assert.Equal(expected, UnlockViewModel.DescribeLock(Enum.Parse<VaultLockReason>(reason), new DateTimeOffset(2026, 9, 25, 14, 32, 5, TimeSpan.Zero), TimeSpan.FromMinutes(5)));

    [Theory]
    [InlineData(1, "1 minute")]
    [InlineData(60, "1 hour")]
    [InlineData(90, "1 hour 30 minutes")]
    [InlineData(480, "8 hours")]
    public void The_idle_note_names_the_timeout_in_force(int minutes, string words) =>
        Assert.EndsWith($"· idle {words}", UnlockViewModel.DescribeLock(VaultLockReason.Idle, DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(minutes)), StringComparison.Ordinal);

    [Fact]
    public void A_lock_the_screen_follows_is_described_and_a_launch_is_not()
    {
        _vault.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var launched = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { }))
        {
            Assert.False(launched.HasLockNote);
        }

        using var locked = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Requested);
        Assert.True(locked.HasLockNote);
        Assert.EndsWith("· from the terminal", locked.LockNote, StringComparison.Ordinal);
    }

    [Fact]
    public void The_heading_names_the_vault_or_invites_one()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        Assert.Empty(model.Heading);
        Assert.True(model.Offer(_vault.Path_));
        Assert.Equal(Path.GetFileNameWithoutExtension(_vault.Path_), model.Heading);
        Assert.Equal(Path.GetFileName(_vault.Path_), model.SelectedName);
    }

    [Fact]
    public void The_vaults_this_computer_opened_are_listed_by_name_with_the_selected_one_chosen()
    {
        _vault.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        Assert.True(model.HasRecent);
        var row = Assert.Single(model.Recent);
        Assert.Equal(Path.GetFileNameWithoutExtension(_vault.Path_), row.Title);
        Assert.Same(row, model.SelectedRecent);
    }

    /// <summary>A listed vault whose file is gone says so and offers Locate… and Remove from list, and removing it forgets it on every list.</summary>
    [Fact]
    public void A_missing_vault_is_shown_missing_and_removing_it_forgets_it_everywhere()
    {
        var gone = Path.Combine(_vault.Home, "gone.kdbx");
        RememberWithGone(gone);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        model.SelectedRecent = model.Recent.Single(row => row.Path == gone);

        Assert.False(model.Recent.Single(row => row.Path == gone).Exists);
        Assert.Null(model.SelectedPath);
        Assert.True(model.HasLooseError);
        Assert.Equal(gone, model.MissingPath);

        model.ForgetMissingCommand.Execute(null);

        Assert.False(model.HasMissing);
        Assert.False(model.HasMessage);
        Assert.Equal([_vault.Path_], model.Recent.Select(row => row.Path));
        Assert.Equal([_vault.Path_], Core.Recent.RecentVaults.Load(KeypasteHome.RecentPath(_vault.Home)).Select(vault => vault.Path));
        Assert.Equal([_vault.Path_], Core.Settings.LocalAccount.Vaults(_vault.Home));
        Assert.Equal(_vault.Path_, Core.Settings.ChosenVault.Read(_vault.Home));
    }

    /// <summary>Locate… on a missing vault lists the file the person found in its place, on every list, and selects it.</summary>
    [Fact]
    public async Task A_missing_vault_located_elsewhere_takes_its_place_and_is_selected()
    {
        var gone = Path.Combine(_vault.Home, "gone.kdbx");
        RememberWithGone(gone);
        var moved = Path.Combine(_vault.Home, "moved.kdbx");
        KeePassInterop.WriteForeignUnchecked(moved, Encoding.UTF8.GetBytes("moved"), null, "Argon2id", "ChaCha20");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker { ExistingPath = moved }, () => { });
        model.SelectedRecent = model.Recent.Single(row => row.Path == gone);

        await model.LocateMissingAsync();

        Assert.Equal(Path.GetFullPath(moved), model.SelectedPath);
        Assert.False(model.HasMissing);
        Assert.Equal([_vault.Path_, Path.GetFullPath(moved)], model.Recent.Select(row => row.Path));
        Assert.Equal([_vault.Path_, Path.GetFullPath(moved)], Core.Settings.LocalAccount.Vaults(_vault.Home));
        Assert.Equal(Path.GetFullPath(moved), Core.Settings.ChosenVault.Read(_vault.Home));
    }

    /// <summary>
    /// Locate… names the AI tools pinned to the missing vault's old place and hands them on to be moved only once the vault opens
    /// at the new one, since a KeePass file carries nothing that says it is the same vault (BACKLOG, 2026-11-30).
    /// </summary>
    [Fact]
    public async Task A_located_vault_hands_on_the_AI_tools_pinned_to_its_old_place_only_once_it_opens()
    {
        var gone = Path.Combine(_vault.Home, "gone.kdbx");
        RememberWithGone(gone);
        var moved = Path.Combine(_vault.Home, "moved.kdbx");
        KeePassInterop.WriteForeignUnchecked(moved, Encoding.UTF8.GetBytes("moved"), null, "Argon2id", "ChaCha20");
        var tools = Path.Combine(_vault.Home, "tools-home");
        var machine = McpClientMachine.From(
            name => name is "HOME" or "USERPROFILE" ? tools : name is "APPDATA" or "LOCALAPPDATA" ? Path.Combine(tools, "AppData") : null,
            McpClientMachine.CurrentPlatform);
        var cursor = McpClientCatalog.Find("cursor")!;
        var config = cursor.Configuration!.PathOn(machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, new System.Text.Json.Nodes.JsonObject
        {
            ["mcpServers"] = new System.Text.Json.Nodes.JsonObject { ["keypaste"] = Registration(machine, gone).FileEntry(typed: false) },
        }.ToJsonString());
        var connector = new ClientConnector(new StartsNothing(), machine, ApproverOverride: null, () => new McpBridgeTargetResult(null, "unused"), _ => null);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker { ExistingPath = moved }, () => { }, tools: () => connector);
        model.SelectedRecent = model.Recent.Single(row => row.Path == gone);

        var before = File.ReadAllText(config);

        await model.LocateMissingAsync();

        Assert.Equal("Once it opens, keypaste points Cursor at this new place.", model.Message);
        Assert.Null(model.ToolsToMove);
        Assert.Equal(before, File.ReadAllText(config));

        foreach (var c in "moved")
        {
            model.Type(c);
        }

        await model.UnlockAsync();

        Assert.True(session.IsUnlocked, model.Message);
        Assert.Equal((gone, Path.GetFullPath(moved)), model.ToolsToMove);
        Assert.Equal(before, File.ReadAllText(config));

        McpServerRegistration Registration(McpClientMachine on, string vault)
        {
            Assert.True(McpServerLocator.TryPin(on, _vault.Home, null, [vault], null, out var pins));
            Assert.True(McpServerRegistration.TryCreate(new McpServerCommand(Path.Combine(_vault.Home, "keypaste"), ["mcp"]), pins, "cursor", [], out var registration, out var error), error);
            return registration;
        }
    }

    [Fact]
    public void A_tool_that_still_names_a_moved_vaults_old_place_is_named_with_what_to_run()
    {
        var claude = McpClientCatalog.Find("claude-code")!;
        var codex = McpClientCatalog.Find("codex")!;
        var cursor = McpClientCatalog.Find("cursor")!;

        var gemini = McpClientCatalog.Find("gemini-cli")!;

        Assert.Null(ShellViewModel.ToolsMoved([], "/v/moved.kdbx"));
        Assert.Equal(
            "Claude Code and Cursor now reach this vault in its new place. The first original of Cursor's file is kept as /h/.cursor/mcp.json.keypaste-backup. "
                + "Codex still names this vault's old place, since Codex refused; run keypaste setup --tool codex --vault \"/v/moved.kdbx\". "
                + "Gemini CLI starts no keypaste now: keypaste removed its entry, then adding it back failed, since it said no; run keypaste setup --tool gemini-cli --vault \"/v/moved.kdbx\".",
            ShellViewModel.ToolsMoved(
                [new(claude, null), new(codex, "Codex refused"), new(cursor, null) { Backup = "/h/.cursor/mcp.json.keypaste-backup" }, new(gemini, "it said no") { Removed = true }],
                "/v/moved.kdbx"));
    }

    private sealed class StartsNothing : Core.Processes.IProcessRunner
    {
        public Core.Processes.ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout) =>
            new(ToolFound: false, ExitCode: -1, string.Empty, string.Empty);
    }

    /// <summary>The vault this test opens, then one whose file is gone, which every list names and is the chosen vault.</summary>
    private void RememberWithGone(string gone)
    {
        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(_vault.Home),
            [new(_vault.Path_, AppClock.Start), new(gone, AppClock.Start.AddHours(-1))]);
        Assert.True(Core.Settings.LocalAccount.Hold(_vault.Home, _vault.Path_));
        Assert.True(Core.Settings.LocalAccount.Hold(_vault.Home, gone));
        Assert.Equal(Core.Settings.ChooseOutcome.Chosen, Core.Settings.ChosenVault.Choose(_vault.Home, gone, onlyIfNone: false));
    }

    [Fact]
    public void An_in_place_file_arrives_with_its_keyfile()
    {
        _vault.RememberSelf();
        var keyfile = Path.Combine(_vault.Home, "foreign.keyx");
        File.WriteAllBytes(keyfile, RandomNumberGenerator.GetBytes(64));
        var foreign = Path.Combine(_vault.Home, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(foreign, Encoding.UTF8.GetBytes("in-place"), keyfile, "Argon2id", "ChaCha20");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        Assert.True(model.Offer(foreign, keyfile));
        Assert.Equal(Path.GetFullPath(foreign), model.SelectedPath);
        Assert.Equal(Path.GetFullPath(keyfile), model.KeyfilePath);
        Assert.True(model.CanTypePassword);
    }

    [Fact]
    public void A_handed_over_file_is_named_as_any_other_vault()
    {
        var foreign = Path.Combine(_vault.Home, "handed.kdbx");
        KeePassInterop.WriteForeignUnchecked(foreign, Encoding.UTF8.GetBytes("in-place"), null, "Argon2id", "ChaCha20");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        Assert.True(model.Offer(foreign, null));
        Assert.Equal("handed", model.Heading);
        Assert.False(model.HasMessage);
    }

    [Fact]
    public async Task A_wrong_password_is_an_error_and_a_note_is_not()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });
        Assert.True(model.Offer(_vault.Path_));

        model.Type('x');
        await model.UnlockAsync();

        Assert.True(model.IsError);
        Assert.False(model.HasNote);
        Assert.False(model.HasLooseError);

        model.Message = "A note.";
        Assert.False(model.IsError);
        Assert.True(model.HasNote);
    }

    /// <summary>Choosing a vault and opening the create form announce what reads them, or a binding keeps the last screen.</summary>
    [Fact]
    public async Task Choosing_a_vault_and_creating_one_announce_the_lines_and_buttons_that_read_them()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var picker = new FakeVaultFilePicker { NewPath = Path.Combine(_vault.Home, "new.kdbx") };
        using var model = new UnlockViewModel(session, _vault.Home, picker, () => { });
        var raised = new List<string>();
        model.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        var asked = new List<string>();
        model.UnlockCommand.CanExecuteChanged += (_, _) => asked.Add("unlock");
        model.BrowseCommand.CanExecuteChanged += (_, _) => asked.Add("browse");
        model.CreateCommand.CanExecuteChanged += (_, _) => asked.Add("create");

        Assert.True(model.Offer(_vault.Path_));

        string[] chosen =
        [
            nameof(UnlockViewModel.SelectedName), nameof(UnlockViewModel.HasSelection), nameof(UnlockViewModel.Heading),
            nameof(UnlockViewModel.CanTypePassword), nameof(UnlockViewModel.ShowsWelcome), nameof(UnlockViewModel.HasLooseError),
        ];
        Assert.Empty(chosen.Except(raised));
        Assert.Contains("unlock", asked);

        raised.Clear();
        asked.Clear();
        await model.StartCreateAsync();

        string[] creating =
        [
            nameof(UnlockViewModel.IsCreating), nameof(UnlockViewModel.IsOpening), nameof(UnlockViewModel.OffersRestore),
            nameof(UnlockViewModel.NewVaultName), nameof(UnlockViewModel.ShowsWelcome),
        ];
        Assert.Empty(creating.Except(raised));
        Assert.Equal(["browse", "create"], asked.Distinct().Order(StringComparer.Ordinal));

        // No vault was opened here, so this is the vault screen's create form, whose Open a file… the chord also reaches (#237).
        Assert.True(model.OffersOpenAFile);
        Assert.True(model.BrowseCommand.CanExecute(null));
    }

    [Fact]
    public void A_file_that_is_not_a_vault_is_not_offered_with_a_keyfile()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        Assert.False(model.Offer(_vault.ImposterPath, _vault.ImposterPath));
        Assert.Null(model.KeyfilePath);
        Assert.False(model.HasSelection);
    }
    [Fact]
    public async Task A_wrong_password_marks_the_field_refused_until_the_next_keystroke_and_no_other_refusal_does()
    {
        _vault.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        model.Type('x');
        await model.UnlockAsync();

        Assert.True(model.IsPasswordRefused);
        Assert.Equal("Wrong password or key file.", model.Message);
        Assert.Equal(0, model.MaskedLength);

        model.Type('y');
        Assert.False(model.IsPasswordRefused);

        model.ClearPassword();
        Assert.False(model.Offer(_vault.ImposterPath));
        Assert.True(model.IsError);
        Assert.False(model.IsPasswordRefused);
    }

    [Fact]
    public void A_vault_dropped_here_that_this_computer_never_opened_is_listed_in_the_sidebar_while_it_is_chosen()
    {
        _vault.RememberSelf();
        var other = Path.Combine(_vault.Home, "other.kdbx");
        File.Copy(_vault.Path_, other);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        Assert.True(model.TakeDrop(other));

        Assert.Equal([Path.GetFullPath(other), _vault.Path_], model.Recent.Select(row => row.Path));
        Assert.Equal(Path.GetFullPath(other), model.SelectedRecent?.Path);
        Assert.Equal([_vault.Path_], Core.Recent.RecentVaults.Load(KeypasteHome.RecentPath(_vault.Home)).Select(vault => vault.Path));

        model.SelectedRecent = model.Recent.Single(row => row.Path == _vault.Path_);
        Assert.Equal([_vault.Path_], model.Recent.Select(row => row.Path));
    }

    [Fact]
    public void A_vault_takes_one_hue_from_its_name_wherever_it_is_listed()
    {
        _vault.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });

        var row = Assert.Single(model.Recent);
        Assert.Equal(row.Hue, model.SelectedHue);
        Assert.Equal(row.Hue, new KeePassXcDatabaseItem(Path.Combine(Path.GetTempPath(), Path.GetFileName(_vault.Path_))).Hue);
        Assert.Equal(new RecentVaultItem("/a/acme.kdbx", exists: true).Hue, new RecentVaultItem("/a/acme.kdbx", exists: true).Hue);
        Assert.NotEqual(new RecentVaultItem("/a/acme.kdbx", exists: true).Hue, new RecentVaultItem("/a/personal.kdbx", exists: true).Hue);
    }
    [Fact]
    public async Task A_wrong_key_file_alone_marks_the_key_file_not_the_empty_password_field()
    {
        _vault.RememberSelf();
        var keyfile = Path.Combine(_vault.Home, "wrong.keyx");
        File.WriteAllText(keyfile, "not this vault's key");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, _vault.Home, new FakeVaultFilePicker(), () => { });
        Assert.True(model.Offer(_vault.Path_, keyfile));

        await model.UnlockAsync();

        Assert.True(model.IsError);
        Assert.False(model.IsPasswordRefused);
        Assert.True(model.IsKeyfileRefused);

        model.Type('x');
        await model.UnlockAsync();
        Assert.True(model.IsPasswordRefused);
        Assert.True(model.IsKeyfileRefused);

        model.Type('y');
        Assert.False(model.IsPasswordRefused);
        Assert.False(model.IsKeyfileRefused);
    }
}
