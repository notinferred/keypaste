using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Shell;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste hook export</c> loads a project folder's stage only through the process holding the vault unlocked, only
/// into an interactive terminal that no AI agent runs, and never opens the vault; locked or unanswered, it loads nothing
/// and unloads what it loaded (T-65).
/// </summary>
[Trait("Level", "Integration")]
public sealed class HookCommandTests : IAsyncLifetime
{
    private const string _value = "sk_live_hook_sentinel_'$(touch pwned)`id`";

    private readonly CliHarness _harness = new();
    private readonly string _folder;
    private readonly ShellOwner _owner = new();

    public HookCommandTests()
    {
        _folder = Path.Combine(_harness.Directory, "acme");
        Directory.CreateDirectory(Path.Combine(_folder, "src"));
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
        _harness.Environment[VaultLocator.EnvironmentVariable] = _harness.VaultPath;
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _owner.Pipe;
        _harness.Prompt.Interactive = true;
        _harness.StderrIsTerminal = true;
        _harness.WorkingDirectory = Path.Combine(_folder, "src");
        SealedBytes();
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _owner.DisposeAsync();
        _harness.Dispose();
    }

    private int Export(string state = HookState.None, params string[] more) =>
        _harness.Run(["hook", "export", "zsh", "--shell-pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--state", state, .. more]);

    /// <summary>The state the last export left the shell holding.</summary>
    private string StateAfter()
    {
        const string Kept = $"export {HookState.EnvironmentVariable}=";
        return _harness.Out.Split('\n').Last(text => text.StartsWith(Kept, StringComparison.Ordinal))[Kept.Length..].Trim('\'');
    }

    /// <summary>The app open and locked on the vault, its requests held in <paramref name="waiting"/>.</summary>
    private LockedAppEndpoint LockedApp(WaitingToUnlock waiting, Action<UnlockWait> added)
    {
        var vault = VaultIdentity.Of(KeypasteHome.Resolve(_harness.Directory), _harness.VaultPath);
        return LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(vault), vault, waiting, added, _ => { }, TimeProvider.System);
    }

    private void Clear()
    {
        _harness.Stdout.GetStringBuilder().Clear();
        _harness.Stderr.GetStringBuilder().Clear();
    }

    /// <summary>What the shell holds after loading the folder's sealed file as it is now.</summary>
    private string LoadedState(string folder, string vault, params string[] names) =>
        new HookState { Folder = folder, Vault = vault, Project = _projectId, Stage = "dev", Loaded = names, File = Digest() }.Encode();

    private string Digest() =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(_folder, EnvReferenceFile.FileName))))[..32];

    [Fact]
    public void Entering_the_folder_loads_its_stage_through_the_holder_and_prints_no_value_on_stderr()
    {
        _owner.Releases(("API_TOKEN", _value));

        _harness.AssertExit(0, Export());

        Assert.Contains($"export API_TOKEN={ShellExport.PosixQuoted(_value)}", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("loaded acme (dev): API_TOKEN", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Err, StringComparison.Ordinal);
        Assert.Contains("Ctrl+C to skip", _harness.Err, StringComparison.Ordinal);

        var asked = Assert.Single(_owner.Loads);
        Assert.Equal((_projectId, "dev", _folder, ShellKind.Zsh), (asked.Project, asked.Stage, asked.Directory, asked.Shell));
        Assert.Equal(_harness.VaultPath, asked.Vault);
        Assert.Equal(ShellOwner.Session, asked.Session);
        Assert.Equal(["API_TOKEN"], HookState.Parse(StateAfter()).Loaded);
    }

    [Fact]
    public void It_never_opens_the_vault_or_asks_for_a_password()
    {
        _owner.Releases(("API_TOKEN", _value));
        File.Delete(_harness.VaultPath);

        _harness.AssertExit(0, Export());

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.Prompt.SecretPrompts);
        Assert.False(File.Exists(_harness.VaultPath));

        var source = File.ReadAllText(Path.Combine(SourceRoot(), "src", "Keypaste.Cli", "Commands", "HookCommand.cs"));
        Assert.DoesNotContain("VaultSession", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Vault.Open", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ReadSecret", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Without_a_terminal_on_stdin_and_stderr_it_loads_nothing_and_unloads(bool stdin, bool stderr)
    {
        _owner.Releases(("API_TOKEN", _value));
        _harness.Prompt.Interactive = stdin;
        _harness.StderrIsTerminal = stderr;

        _harness.AssertExit(ExitCode.UsageError, Export(LoadedState(_folder, _harness.VaultPath, "API_TOKEN")));

        Assert.Empty(_owner.Loads);
        Assert.Equal(0, _owner.Attaches);
        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Out, StringComparison.Ordinal);
        Assert.Contains("interactive terminal", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CLAUDECODE")]
    [InlineData("CODEX_SANDBOX")]
    [InlineData("CODEX_SANDBOX_NETWORK_DISABLED")]
    public void An_agents_terminal_gets_nothing(string marker)
    {
        _owner.Releases(("API_TOKEN", _value));
        _harness.Environment[marker] = "1";

        _harness.AssertExit(ExitCode.UsageError, Export(LoadedState(_folder, _harness.VaultPath, "API_TOKEN")));

        Assert.Equal(0, _owner.Attaches);
        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.Contains(marker, _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Locked_it_loads_nothing_unloads_and_says_so_once()
    {
        _owner.Locked = true;

        _harness.AssertExit(0, Export(LoadedState(_folder, _harness.VaultPath, "API_TOKEN")));

        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("export API_TOKEN='", _harness.Out, StringComparison.Ordinal);
        Assert.Single(_harness.Err.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("unloaded API_TOKEN", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_owner.Loads);

        var state = StateAfter();
        Clear();
        _harness.AssertExit(0, Export(state));

        Assert.Equal(string.Empty, _harness.Out + _harness.Err);
    }

    [Fact]
    public void Entering_the_folder_while_the_app_has_the_vault_locked_puts_a_row_up_and_returns_at_once_and_the_next_prompt_after_the_unlock_loads()
    {
        _owner.Releases(("API_TOKEN", _value));
        _owner.Locked = true;
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = LockedApp(waiting, _ => { });

        _harness.AssertExit(0, Export());

        // Returned with the row up and nothing waiting on it: the request leaves no prompt held.
        var row = Assert.Single(waiting.Waiting);
        Assert.Equal((UnlockWaitKind.Terminal, "terminal"), (row.Kind, row.Requester));
        Assert.StartsWith("load ", row.Asked, StringComparison.Ordinal);
        Assert.Contains("keypaste is locked; unlock it in the keypaste app and the next prompt here loads it", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_owner.Loads);

        var state = StateAfter();
        Clear();
        _harness.AssertExit(0, Export(state));
        Assert.Single(waiting.Waiting);
        Assert.Equal(string.Empty, _harness.Err);

        // That prompt changed nothing, so the shell still holds the state the first left it.
        _owner.Locked = false;
        waiting.Unlocked(_harness.VaultPath);
        Clear();
        _harness.AssertExit(0, Export(state));

        Assert.Contains($"export API_TOKEN={ShellExport.PosixQuoted(_value)}", _harness.Out, StringComparison.Ordinal);
        Assert.Single(_owner.Loads);
        Assert.Empty(_harness.Prompt.SecretPrompts);
    }

    [Fact]
    public void With_no_approver_it_loads_nothing_with_one_dim_line()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = ServedOwner.NewPipeName();

        _harness.AssertExit(0, Export());

        Assert.DoesNotContain("API_TOKEN", _harness.Out, StringComparison.Ordinal);
        var line = Assert.Single(_harness.Err.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("not loaded", line, StringComparison.Ordinal);
    }

    /// <summary>An app that is there and turns the hook away is not a closed or a locked one: it says so once a folder and starts no second app.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_the_app_out_of_reach_it_says_so_once_and_starts_no_app(bool unlocked)
    {
        var pipe = ServedOwner.NewPipeName();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = pipe;
        using var starter = new FakeAppStarter(() => null);
        _harness.App = starter;
        using var app = new RefusingPipe(unlocked ? pipe : LockedAppEndpoint.NameFor(VaultIdentity.Of(KeypasteHome.Resolve(_harness.Directory), _harness.VaultPath)));

        _harness.AssertExit(0, Export());

        Assert.DoesNotContain("API_TOKEN", _harness.Out, StringComparison.Ordinal);
        var line = Assert.Single(_harness.Err.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("not loaded: can't reach the keypaste app; `keypaste doctor` says what to do", line, StringComparison.Ordinal);
        Assert.Equal(0, starter.Starts);

        var state = StateAfter();
        Clear();
        _harness.AssertExit(0, Export(state));

        Assert.Equal(string.Empty, _harness.Out + _harness.Err);
        Assert.Equal(0, starter.Starts);
    }

    [Fact]
    public void With_no_app_in_the_home_the_variable_names_what_was_loaded_unloads_naming_that_home()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = ServedOwner.NewPipeName();

        _harness.AssertExit(0, Export(LoadedState(_folder, _harness.VaultPath, "API_TOKEN")));

        Assert.Contains($"unloaded API_TOKEN: no keypaste app using {KeypasteHome.EnvironmentVariable}={_harness.Environment[KeypasteHome.EnvironmentVariable]} has the vault unlocked", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void With_the_vault_held_by_an_app_that_is_not_listening_it_says_so_and_starts_no_app()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = ServedOwner.NewPipeName();
        using var starter = new FakeAppStarter(() => null);
        _harness.App = starter;
        using var held = _harness.HoldAsTheApp();

        _harness.AssertExit(0, Export());

        Assert.Contains("not loaded: can't reach the keypaste app; `keypaste doctor` says what to do", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, starter.Starts);
    }

    [Fact]
    public void With_the_app_out_of_reach_what_was_loaded_unloads_saying_why()
    {
        var pipe = ServedOwner.NewPipeName();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = pipe;
        using var app = new RefusingPipe(pipe);

        _harness.AssertExit(0, Export(LoadedState(_folder, _harness.VaultPath, "API_TOKEN")));

        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("unloaded API_TOKEN: can't reach the keypaste app", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void With_keypaste_closed_entering_the_folder_starts_the_app_beside_it_once_and_returns_at_once_S0008c()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = ServedOwner.NewPipeName();
        using var app = new FakeAppStarter(() => null);
        _harness.App = app;

        _harness.AssertExit(0, Export());

        Assert.Equal(1, app.Starts);
        Assert.DoesNotContain("API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("keypaste is opening; unlock it in the keypaste app and the next prompt here loads it", _harness.Err, StringComparison.Ordinal);

        // The next prompt in the folder starts nothing again.
        var state = StateAfter();
        Clear();
        _harness.AssertExit(0, Export(state));
        Assert.Equal(1, app.Starts);
        Assert.Empty(_harness.Prompt.SecretPrompts);
    }

    [Fact]
    public void A_denial_is_kept_until_the_shell_leaves_the_folder()
    {
        _owner.Declines = true;

        _harness.AssertExit(0, Export());
        Assert.Contains("denied until this terminal leaves this folder", _harness.Err, StringComparison.Ordinal);
        var denied = StateAfter();

        Clear();
        _harness.AssertExit(0, Export(denied));
        Assert.Single(_owner.Loads);
        Assert.Equal(string.Empty, _harness.Out);

        _harness.WorkingDirectory = _harness.Directory;
        Clear();
        _harness.AssertExit(0, Export(denied));
        var left = StateAfter();
        Assert.Null(HookState.Parse(left).Folder);

        _harness.WorkingDirectory = _folder;
        _harness.AssertExit(0, Export(left));
        Assert.Equal(2, _owner.Loads.Count);
    }

    [Fact]
    public void Leaving_the_folder_unloads_and_restores_earlier_values()
    {
        _harness.WorkingDirectory = _harness.Directory;
        _harness.Environment[HookState.EarlierPrefix + "API_TOKEN"] = "the-persons-own";

        _harness.AssertExit(0, Export(LoadedState(_folder, _harness.VaultPath, "API_TOKEN")));

        Assert.Contains(
            "unset API_TOKEN; if [ -n \"${KEYPASTE_EARLIER_API_TOKEN+x}\" ]; then export API_TOKEN=\"$KEYPASTE_EARLIER_API_TOKEN\"; unset KEYPASTE_EARLIER_API_TOKEN; fi",
            _harness.Out,
            StringComparison.Ordinal);
        Assert.DoesNotContain("the-persons-own", _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, _owner.Attaches);
    }

    [Fact]
    public void Entering_a_manual_folder_unloads_the_previous_stage_but_keeps_the_terminals_choice()
    {
        var previous = Path.Combine(_harness.Directory, "previous");
        var loaded = HookState.Parse(LoadedState(previous, _harness.VaultPath, "API_TOKEN")) with { Chosen = "staging", Stage = "staging" };
        _owner.Refuses = (EnvOutcome.Unauthorized, "automatic loading is off");

        _harness.AssertExit(0, Export(loaded.Encode()));

        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("automatic loading is off", _harness.Err, StringComparison.Ordinal);
        Assert.Equal("staging", Assert.Single(_owner.Loads).Stage);
        var manual = HookState.Parse(StateAfter());
        Assert.Empty(manual.Loaded);
        Assert.Equal("staging", manual.Chosen);

        Clear();
        _harness.AssertExit(0, Export(manual.Encode()));
        Assert.Single(_owner.Loads);
        Assert.Equal(string.Empty, _harness.Out + _harness.Err);
    }

    [Fact]
    public void A_standing_grant_reloads_nothing_and_an_ended_one_unloads()
    {
        var loaded = LoadedState(_folder, _harness.VaultPath, "API_TOKEN");
        _owner.Alive = true;

        _harness.AssertExit(0, Export(loaded));
        Assert.Equal(string.Empty, _harness.Out);
        Assert.Empty(_owner.Loads);

        _owner.Alive = false;
        _harness.AssertExit(0, Export(loaded));
        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("unloaded API_TOKEN", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_owner.Loads);
    }

    [Fact]
    public void A_value_changed_in_the_vault_is_loaded_again_under_a_standing_grant()
    {
        _owner.Releases(("API_TOKEN", "before"));
        _harness.AssertExit(0, Export());
        var loaded = StateAfter();
        (_owner.Alive, _owner.Changed) = (true, true);
        _owner.Releases(("API_TOKEN", "after"));
        Clear();

        _harness.AssertExit(0, Export(loaded));

        Assert.Equal(2, _owner.Loads.Count);
        Assert.Contains("export API_TOKEN='after'", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>The check a shell makes before a command clears a locked vault's values first, and says the command starts without them.</summary>
    [Fact]
    public void A_command_typed_after_the_vault_locked_starts_without_its_values_and_says_so()
    {
        _owner.Releases(("API_TOKEN", _value));
        _harness.AssertExit(0, Export());
        var loaded = StateAfter();
        _owner.Locked = true;
        Clear();

        _harness.AssertExit(0, Export(loaded, "--before=npm start"));

        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("unloaded API_TOKEN", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Refused_names_are_named_on_stderr_and_never_loaded()
    {
        _owner.Releases(("PATH", "/tmp/evil"), ("LD_PRELOAD", "/tmp/evil.so"), ("API_TOKEN", _value));

        _harness.AssertExit(0, Export());

        Assert.DoesNotContain("evil", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("PATH not loaded", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("LD_PRELOAD not loaded", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste run", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("export API_TOKEN=", _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void A_protected_stage_never_loads_into_a_terminal_even_when_chosen()
    {
        _owner.Releases(("API_TOKEN", _value));

        _harness.AssertExit(0, Export(HookState.None, "--stage", "prod"));
        Assert.Contains("keypaste run -s prod", _harness.Err, StringComparison.Ordinal);
        var noted = StateAfter();

        Clear();
        _harness.AssertExit(0, Export(noted));
        Assert.Equal(string.Empty, _harness.Out + _harness.Err);

        _harness.AssertExit(0, Export(HookState.None, "--stage", "production"));
        Assert.Contains("never loads into a terminal", _harness.Err, StringComparison.Ordinal);

        Assert.Equal(0, _owner.Attaches);
        Assert.DoesNotContain("export API_TOKEN=", _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refusal_the_approver_makes_unasked_is_said_once_and_kept_until_the_shell_leaves()
    {
        _owner.Refuses = (EnvOutcome.Unauthorized, "a program between keypaste and the shell is not a shell");

        _harness.AssertExit(0, Export());
        Assert.Contains("is not a shell", _harness.Err, StringComparison.Ordinal);
        var refused = StateAfter();

        Clear();
        _harness.AssertExit(0, Export(refused));
        Assert.Single(_owner.Loads);
        Assert.Equal(string.Empty, _harness.Out + _harness.Err);
    }

    [Fact]
    public void A_busy_approver_is_asked_again_at_a_later_prompt_said_once()
    {
        _owner.Refuses = (EnvOutcome.Declined, "another request is waiting for an answer; ask again once it has one");
        _owner.RefusalMethod = AuditMethod.Busy;

        _harness.AssertExit(0, Export());
        Assert.Contains("not loaded yet", _harness.Err, StringComparison.Ordinal);
        var busy = StateAfter();
        Assert.False(HookState.Parse(busy).Declined);

        Clear();
        _owner.Refuses = null;
        _owner.Releases(("API_TOKEN", _value));
        _harness.AssertExit(0, Export(busy));
        Assert.Equal(2, _owner.Loads.Count);
        Assert.Contains("export API_TOKEN=", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>A vault that differs from its file is said once and asked for no load until it doesn't, so no prompt repeats a line or records a refusal.</summary>
    [Theory]
    [InlineData(EnvOutcome.ChangedOnDisk, "another program saved the vault file")]
    [InlineData(EnvOutcome.Unsaved, "the vault holds a change that has not been saved")]
    public void A_load_the_vaults_own_state_puts_off_is_said_once_and_loads_once_that_passes(EnvOutcome outcome, string reason)
    {
        _owner.Refuses = (outcome, string.Empty);
        _owner.RefusalMethod = AuditMethod.VaultChanged;
        _owner.Held = true;

        _harness.AssertExit(0, Export());
        Assert.Contains($"not loaded yet: {reason}", _harness.Err, StringComparison.Ordinal);
        var state = StateAfter();
        Assert.False(HookState.Parse(state).Declined);

        for (var prompt = 0; prompt < 3; prompt++)
        {
            Clear();
            _harness.AssertExit(0, Export(state));
            Assert.Equal(string.Empty, _harness.Out + _harness.Err);
            Assert.Single(_owner.Loads);
        }

        Clear();
        _owner.Held = false;
        _owner.Refuses = null;
        _owner.Releases(("API_TOKEN", _value));
        _harness.AssertExit(0, Export(state));
        Assert.Equal(2, _owner.Loads.Count);
        Assert.Contains("export API_TOKEN=", _harness.Out, StringComparison.Ordinal);
        Assert.Null(HookState.Parse(StateAfter()).Held);
    }

    /// <summary>A keypaste that does not say whether a load would be put off is asked again, and the same reason is not repeated; another one is.</summary>
    [Fact]
    public void A_reason_already_told_is_not_repeated_and_a_new_one_is()
    {
        _owner.Refuses = (EnvOutcome.ChangedOnDisk, string.Empty);
        _harness.AssertExit(0, Export());
        var state = StateAfter();

        Clear();
        _harness.AssertExit(0, Export(state));
        Assert.Equal(2, _owner.Loads.Count);
        Assert.Equal(string.Empty, _harness.Err);

        Clear();
        _owner.Refuses = (EnvOutcome.Unsaved, string.Empty);
        _harness.AssertExit(0, Export(state));
        Assert.Contains("not loaded yet: the vault holds a change that has not been saved", _harness.Err, StringComparison.Ordinal);

        Clear();
        _owner.Locked = true;
        _harness.AssertExit(0, Export(state));
        Assert.Contains("not loaded: ", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>Busy and a moment's cooldown are told from a person's Deny by the reply's code, never by its words.</summary>
    [Theory]
    [InlineData(AuditMethod.Busy, "the approver has a question open")]
    [InlineData(AuditMethod.Cooldown, "refused just now")]
    public void Busy_and_cooldown_are_asked_again_by_their_code_whatever_the_words(AuditMethod method, string reason)
    {
        _owner.Refuses = (EnvOutcome.Declined, reason);
        _owner.RefusalMethod = method;

        _harness.AssertExit(0, Export());

        Assert.Contains("not loaded yet", _harness.Err, StringComparison.Ordinal);
        Assert.False(HookState.Parse(StateAfter()).Declined);
    }

    /// <summary>A Deny is kept until the shell leaves, even worded as busy, and so is a refusal carrying no code.</summary>
    [Theory]
    [InlineData(AuditMethod.Prompt)]
    [InlineData(null)]
    public void A_deny_worded_as_busy_is_kept_as_a_deny(AuditMethod? method)
    {
        _owner.Refuses = (EnvOutcome.Declined, "another request is waiting for an answer; ask again once it has one");
        _owner.RefusalMethod = method;

        _harness.AssertExit(0, Export());

        Assert.Contains("denied until this terminal leaves this folder", _harness.Err, StringComparison.Ordinal);
        Assert.True(HookState.Parse(StateAfter()).Declined);
    }

    [Fact]
    public void Stage_switches_the_terminals_stage_and_unloads_the_last_one_first()
    {
        _owner.Releases(("API_TOKEN", _value));

        _harness.AssertExit(0, Export(LoadedState(_folder, _harness.VaultPath, "API_TOKEN", "OLD_ONLY"), "--stage", "staging"));

        Assert.Equal("staging", Assert.Single(_owner.Loads).Stage);
        Assert.True(
            _harness.Out.IndexOf("unset OLD_ONLY", StringComparison.Ordinal) < _harness.Out.IndexOf("export API_TOKEN='", StringComparison.Ordinal));
        Assert.Equal("staging", HookState.Parse(StateAfter()).Chosen);
    }

    /// <summary>A sealed file is sent to the app exactly as read, with its folder, and the project is its ID; nothing under its header is read here (T-31, T-65).</summary>
    [Fact]
    public void A_sealed_folder_sends_its_folder_and_exact_bytes_and_loads_dev()
    {
        var bytes = SealedBytes("NOT A LINE THE HOOK READS");
        _owner.Releases(("API_TOKEN", _value));

        _harness.AssertExit(0, Export());

        var asked = Assert.Single(_owner.Loads);
        Assert.Equal(("p4qz9kab", "dev", _folder), (asked.Project, asked.Stage, asked.Folder));
        Assert.Equal(bytes, asked.SealedFile);
        Assert.Contains("acme's .env.keypaste (dev): if asked, allow in the keypaste window", _harness.Err, StringComparison.Ordinal);
        var state = HookState.Parse(StateAfter());
        Assert.Equal(["API_TOKEN"], state.Loaded);
        Assert.NotNull(state.File);
    }

    [Fact]
    public void A_sealed_file_that_changes_after_loading_is_unloaded_and_asked_about_again()
    {
        SealedBytes();
        _owner.Releases(("API_TOKEN", _value));
        _harness.AssertExit(0, Export());
        var loaded = StateAfter();
        _owner.Alive = true;

        Clear();
        _harness.AssertExit(0, Export(loaded));
        Assert.Single(_owner.Loads);

        var changed = SealedBytes("EXTRA=1");
        Clear();
        _harness.AssertExit(0, Export(loaded));

        Assert.Equal(2, _owner.Loads.Count);
        Assert.Equal(changed, _owner.Loads[^1].SealedFile);
        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[acme id=p4qz9kab]\nA=1\n[other id=zzzz9kab]\n", "second project line")]
    [InlineData("big", "larger than the 32 KiB")]
    [InlineData("LOG_LEVEL=debug\n", "names no project")]
    public void A_sealed_file_the_app_could_not_take_loads_nothing_and_asks_nothing(string text, string expected)
    {
        File.WriteAllText(Path.Combine(_folder, EnvReferenceFile.FileName), text == "big" ? "[acme id=p4qz9kab]\n" + new string('#', 40 * 1024) + "\n" : text);

        _harness.AssertExit(ExitCode.UsageError, Export());

        Assert.Contains(expected, _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_owner.Loads);
    }

    private const string _projectId = "p4qz9kab";

    private byte[] SealedBytes(params string[] lines)
    {
        var text = string.Join('\n', [$"[acme id={_projectId}]", .. lines, $"# keypaste-seal: 1 k7f3amnb {new string('A', 43)}", string.Empty]);
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        File.WriteAllBytes(Path.Combine(_folder, EnvReferenceFile.FileName), bytes);
        return bytes;
    }

    /// <summary>No folder keeps a stage: the one <c>keypaste stage</c> picks is the terminal's, chosen anywhere and kept as it moves between folders.</summary>
    [Fact]
    public void Stage_outside_a_project_folder_is_kept_for_the_project_folders_the_terminal_enters()
    {
        _owner.Releases(("API_TOKEN", _value));
        _harness.WorkingDirectory = _harness.Directory;

        _harness.AssertExit(0, Export(HookState.None, "--stage", "staging"));
        Assert.Contains("this terminal uses staging in the project folders it enters", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, _owner.Attaches);
        var chosen = StateAfter();

        _harness.WorkingDirectory = _folder;
        _harness.AssertExit(0, Export(chosen));
        Assert.Equal("staging", Assert.Single(_owner.Loads).Stage);
        var loaded = StateAfter();

        _harness.WorkingDirectory = _harness.Directory;
        _harness.AssertExit(0, Export(loaded));
        var left = HookState.Parse(StateAfter());
        Assert.Null(left.Folder);
        Assert.Equal("staging", left.Chosen);
        Assert.Contains("unset API_TOKEN", _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Ctrl_C_skips_the_question_until_the_shell_comes_back()
    {
        _owner.Holds = true;
        _owner.Asked = () => _harness.Interrupt!();

        _harness.AssertExit(0, Export());

        Assert.Contains("skipped", _harness.Err, StringComparison.Ordinal);
        Assert.True(HookState.Parse(StateAfter()).Declined);
        Assert.DoesNotContain("API_TOKEN", _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Hook_prints_the_install_line_and_init_names_this_keypaste_by_its_absolute_path()
    {
        _harness.AssertExit(0, _harness.Run("hook", "zsh"));
        Assert.Equal(ShellScripts.InstallLine(ShellKind.Zsh), _harness.Out.TrimEnd());
        Assert.Contains("~/.zshrc", _harness.Err, StringComparison.Ordinal);

        Clear();
        _harness.ProcessPath = Path.Combine(_harness.Directory, "it's here", "keypaste");
        _harness.AssertExit(0, _harness.Run("hook", "init", "bash"));
        Assert.Contains($"out=$({ShellExport.PosixQuoted(_harness.ProcessPath)} hook export bash", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>A PowerShell function named keypaste would take the <c>--</c> of <c>keypaste run dev -- npm start</c> for itself.</summary>
    [Fact]
    public void The_PowerShell_hook_puts_no_function_in_front_of_keypaste()
    {
        _harness.AssertExit(0, _harness.Run("hook", "init", "pwsh"));

        Assert.Contains("function global:prompt", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("function global:keypaste ", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("function keypaste", _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Stage_without_the_hook_says_how_to_add_it()
    {
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("stage", "staging"));

        Assert.Contains("keypaste hook zsh", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, _owner.Attaches);
    }

    private static string SourceRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "keypaste.slnx")))
        {
            directory = directory.Parent;
        }

        return directory!.FullName;
    }

    /// <summary>An owner on a pipe of its own that answers only a shell hook, as a test scripts it.</summary>
    private sealed class ShellOwner : IApproverHandler, IAsyncDisposable
    {
        internal const string Session = "shell-owner-session";

        private readonly CancellationTokenSource _stop = new();
        private readonly ApproverListener _listener;
        private readonly Task _running;
        private IReadOnlyList<EnvVariable> _released = [];

        internal ShellOwner()
        {
            Pipe = ServedOwner.NewPipeName();
            _listener = new ApproverListener(Pipe, this);
            _running = _listener.RunAsync(_stop.Token);
        }

        internal string Pipe { get; }

        internal bool Locked { get; set; }

        internal bool Declines { get; set; }

        internal bool Alive { get; set; }

        internal bool Changed { get; set; }

        internal bool Held { get; set; }

        internal bool Holds { get; set; }

        internal (EnvOutcome Outcome, string Reason)? Refuses { get; set; }

        internal AuditMethod? RefusalMethod { get; set; }

        internal Action? Asked { get; set; }

        internal int Attaches { get; private set; }

        internal List<ShellLoadRequest> Loads { get; } = [];

        internal void Releases(params (string Key, string Value)[] variables) =>
            _released = [.. variables.Select(variable => new EnvVariable(variable.Key, variable.Value))];

        public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Attaches++;
            return ValueTask.FromResult(Locked
                ? new AttachReply(null, AuditMethod.VaultLocked, "the vault is locked")
                : new AttachReply(Session, null, string.Empty));
        }

        public async ValueTask<EnvReply> LoadShellAsync(ShellLoadRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Loads.Add(request);

            if (Holds)
            {
                Asked?.Invoke();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (Refuses is { } refusal)
            {
                return new EnvReply(EnvResolved.Refused(request.Project, refusal.Outcome, profile: request.Stage), refusal.Reason) { Refusal = RefusalMethod };
            }

            return Declines
                ? new EnvReply(EnvResolved.Refused(request.Project, EnvOutcome.Declined, profile: request.Stage), "the person said no")
                : new EnvReply(EnvResolved.Released("acme", _released, request.Stage), string.Empty);
        }

        public ValueTask<ShellAliveReply> IsShellGrantAliveAsync(ShellLoadRequest request, string connectionId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ShellAliveReply(Alive, Alive ? string.Empty : "the vault locked since") { Held = Held, Changed = Changed });

        public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<EnvReply> ReleaseEnvAsync(EnvRequest request, string connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Disconnected(string connectionId)
        {
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();

            try
            {
                await _running;
            }
            catch (OperationCanceledException)
            {
            }

            _listener.Dispose();
            _stop.Dispose();
        }
    }
}
