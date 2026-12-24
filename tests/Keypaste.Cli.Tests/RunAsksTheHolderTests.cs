using System.IO.Pipes;
using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Shell;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A plain <c>keypaste run</c> from a terminal asks the app while its claim holds the vault and
/// it answers unlocked, exactly as <c>--session</c> does, and that owner records it; with nothing answering it opens the
/// vault with the master password as before, and <c>--no-session</c> always does. Piped standard input, as a script's is, changes
/// nothing while the app holds the vault. What the shell hook loaded for another stage never reaches the child.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RunAsksTheHolderTests : IDisposable
{
    private const string _master = "run-holder-master-pw";
    private const string _value = "sk_live_run_holder_sentinel";

    private readonly CliHarness _harness = new();
    private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public RunAsksTheHolderTests()
    {
        _harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "dev", "TOKEN", _value);
            vault.Save();
        }

        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.Interactive = true;
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _pipe;
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
    }

    public void Dispose() => _harness.Dispose();

    private int Run(params string[] flags) =>
        _harness.Run(["run", .. flags, "--vault", _harness.VaultPath, "dev", "--", "deploy", "--to", "staging"]);

    private UnlockedOwner Owner(ApprovalAnswer answer) => UnlockedOwner.Start(_harness, _pipe, _master, answer);

    /// <summary>The app open and locked on the vault, its requests held in <paramref name="waiting"/>.</summary>
    private LockedAppEndpoint LockedApp(WaitingToUnlock waiting, Action<UnlockWait> added)
    {
        var vault = VaultIdentity.Of(KeypasteHome.Resolve(_harness.Directory), _harness.VaultPath);
        return LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(vault), vault, waiting, added, _ => { }, TimeProvider.System);
    }

    private string LockedName => LockedAppEndpoint.NameFor(VaultIdentity.Of(KeypasteHome.Resolve(_harness.Directory), _harness.VaultPath));

    /// <summary>The vault's claim, taken as the app takes it when it unlocks.</summary>
    private VaultClaim Hold(OwnerKind holder)
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, holder, out var claim, out var refusal), refusal);
        return claim;
    }

    [Fact]
    public async Task A_plain_run_with_the_vault_locked_in_the_app_waits_on_its_unlock_screen_and_then_asks_the_app_never_for_a_password_T7()
    {
        _harness.Prompt.SecretPrompts.Clear();
        var waiting = new WaitingToUnlock(TimeProvider.System);
        var added = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedApp(waiting, held => added.TrySetResult(held));
        UnlockedOwner? owner = null;
        VaultClaim? claim = null;

        // The person unlocks once the row is up: the app takes the claim and listens, and the list says the vault opened.
        var unlocking = Task.Run(
            async () =>
            {
                await added.Task;
                owner = Owner(ApprovalAnswer.ApprovedOnce);
                claim = Hold(OwnerKind.DesktopApp);
                waiting.Unlocked(_harness.VaultPath);
            },
            TestContext.Current.CancellationToken);

        try
        {
            _harness.AssertExit(0, Run());
            await unlocking;

            Assert.Equal((UnlockWaitKind.Terminal, "run deploy --to staging"), ((await added.Task).Kind, (await added.Task).Asked));
            Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
            Assert.Empty(_harness.Prompt.PromptsSeen);
            Assert.Empty(_harness.Prompt.SecretPrompts);
            Assert.Contains("waiting up to 45 s", _harness.Err, StringComparison.Ordinal);
        }
        finally
        {
            claim?.Dispose();

            if (owner is not null)
            {
                await owner.DisposeAsync();
            }
        }
    }

    [Fact]
    public void A_plain_run_with_the_vault_left_locked_in_the_app_is_refused_and_never_asks_for_a_password_T7()
    {
        _harness.Prompt.SecretPrompts.Clear();
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock);
        using var app = LockedApp(waiting, _ => clock.Advance(WaitingToUnlock.Expiry));

        _harness.AssertExit(ExitCode.InternalError, Run());

        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.Prompt.SecretPrompts);
        Assert.Contains("run this again, so nothing was started", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_keypaste_closed_a_run_in_a_terminal_starts_the_app_beside_it_once_waits_on_its_unlock_and_never_asks_for_a_password_S0008c()
    {
        _harness.Prompt.SecretPrompts.Clear();
        var waiting = new WaitingToUnlock(TimeProvider.System);
        var added = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = new FakeAppStarter(() => LockedApp(waiting, held => added.TrySetResult(held)));
        _harness.App = app;
        UnlockedOwner? owner = null;
        VaultClaim? claim = null;

        var unlocking = Task.Run(
            async () =>
            {
                await added.Task;
                owner = Owner(ApprovalAnswer.ApprovedOnce);
                claim = Hold(OwnerKind.DesktopApp);
                waiting.Unlocked(_harness.VaultPath);
            },
            TestContext.Current.CancellationToken);

        try
        {
            _harness.AssertExit(0, Run());
            await unlocking;

            Assert.Equal([_harness.VaultPath], app.Vaults);
            Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
            Assert.Empty(_harness.Prompt.PromptsSeen);
            Assert.Empty(_harness.Prompt.SecretPrompts);
        }
        finally
        {
            claim?.Dispose();

            if (owner is not null)
            {
                await owner.DisposeAsync();
            }
        }
    }

    [Fact]
    public void With_keypaste_closed_a_start_that_fails_refuses_the_run_with_the_reason_and_asks_for_no_password_S0008c()
    {
        _harness.Prompt.SecretPrompts.Clear();
        using var app = new FakeAppStarter(() => null, fails: "no such file");
        _harness.App = app;

        _harness.AssertExit(ExitCode.InternalError, Run());

        Assert.Equal(1, app.Starts);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Contains("keypaste could not be started: no such file", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("--no-session", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void After_an_uninstall_a_run_starts_nothing_says_why_and_opens_the_vault_here_as_with_keypaste_closed_T81()
    {
        using var app = new FakeAppStarter(() => throw new InvalidOperationException("the app was started"));
        _harness.App = app;
        UninstalledMark.Leave(KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]), DateTimeOffset.UnixEpoch);
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(0, Run());

        Assert.Equal(0, app.Starts);
        Assert.Contains($"keypaste: {UninstalledMark.Reason}", _harness.Err, StringComparison.Ordinal);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
    }

    [Theory]
    [InlineData(false, "--no-session")]
    [InlineData(true, null)]
    public void With_keypaste_closed_piped_input_or_no_session_start_nothing_and_open_the_vault_here_as_before_S0008c(bool piped, string? flag)
    {
        using var app = new FakeAppStarter(() => throw new InvalidOperationException("the app was started"));
        _harness.App = app;
        _harness.Prompt.Interactive = !piped;
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(0, flag is null ? Run() : Run(flag));

        Assert.Equal(0, app.Starts);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
    }

    [Fact]
    public void A_piped_run_whose_input_stays_quiet_says_what_it_waits_for_and_one_given_the_password_says_nothing()
    {
        var clock = new ManualClock();
        _harness.Clock.Timers = clock;
        _harness.Prompt.Interactive = false;
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(0, Run());
        Assert.DoesNotContain("waiting", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, clock.PendingTimers);

        _harness.Prompt.OnPrompt = _ => clock.Advance(VaultSession.QuietInput);
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(0, Run());
        Assert.Contains("keypaste: waiting for the master password on standard input", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void No_session_with_the_vault_locked_in_the_app_still_opens_it_here_and_puts_up_no_row()
    {
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = LockedApp(waiting, _ => { });
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(0, Run("--no-session"));

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
        Assert.Empty(waiting.Waiting);
    }

    [Theory]
    [InlineData(OwnerKind.DesktopApp)]
    public async Task A_plain_run_asks_the_holder_types_no_password_and_is_logged_by_it(OwnerKind holder)
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        using (Hold(holder))
        {
            _harness.AssertExit(0, Run());
        }

        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Contains("answer in its prompt", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Out + _harness.Err, StringComparison.Ordinal);

        var asked = Assert.IsType<EnvReleasePrompt>(owner.Channel.Last);
        Assert.Equal("deploy --to staging", asked.Command);
        Assert.Contains("\"entries\":[\"env/dev/variables\"", Assert.Single(owner.AuditLines()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_with_its_input_piped_asks_the_open_app_too_and_reads_no_password_there()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _harness.Prompt.Interactive = false;

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, Run());
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
        Assert.IsType<EnvReleasePrompt>(owner.Channel.Last);
        Assert.Single(owner.AuditLines());
    }

    /// <summary>A terminal whose hook loaded another stage passes that stage's values to nothing <c>keypaste run</c> starts, and what the terminal had before the hook comes back.</summary>
    [Fact]
    public async Task A_run_gets_its_own_stage_on_top_of_what_the_terminal_had_before_the_hook_loaded_another()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _harness.Environment["ONLY_DEV"] = "from-the-hook";
        _harness.Environment["REPLACED"] = "from-the-hook";
        _harness.Environment[HookState.EarlierPrefix + "REPLACED"] = "the-persons-own";
        _harness.Environment["MINE"] = "untouched";
        _harness.Environment[HookState.EnvironmentVariable] = new HookState { Shell = "zsh:1", Project = "p4qz9kab", Stage = "dev", Loaded = ["ONLY_DEV", "REPLACED", "TOKEN"] }.Encode();

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, Run());
        }

        var given = _harness.ProcessLauncher.Environment;
        Assert.Equal((_value, "the-persons-own", "untouched"), (given["TOKEN"], given["REPLACED"], given["MINE"]));
        Assert.DoesNotContain(given.Keys, name => name == "ONLY_DEV" || name.StartsWith("KEYPASTE_EARLIER_", StringComparison.Ordinal) || name == HookState.EnvironmentVariable);
    }

    [Fact]
    public async Task The_project_verbs_that_read_names_open_the_vault_here_when_the_app_cannot_tell_whose_terminal_asks()
    {
        await using var owner = Owner(ApprovalAnswer.Denied);
        owner.Peer = () => null;
        _harness.Prompt.Enqueue(_master);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, _harness.Run("project", "ls", "--vault", _harness.VaultPath));
        }

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Contains("a terminal it can tell is yours", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("dev", _harness.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("project ls", "dev")]
    [InlineData("project show dev", "TOKEN")]
    [InlineData("project diff dev", "has only the dev stage")]
    public async Task With_the_app_open_the_project_verbs_that_read_names_ask_it_and_need_no_password(string verb, string shown)
    {
        await using var owner = Owner(ApprovalAnswer.Denied);
        owner.Peer = () => PeerLineage.Read(500, "/usr/local/bin/keypaste", new Terminal(), _ => true);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, _harness.Run([.. verb.Split(' '), "--vault", _harness.VaultPath]));
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Null(owner.Channel.Last);
        Assert.Contains(shown, _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    /// <summary><c>dotnet run</c> takes a launch profile's variables over the ones it was started with, which nothing else would say.</summary>
    [Theory]
    [InlineData("dotnet run", true)]
    [InlineData("dotnet run --no-launch-profile", false)]
    [InlineData("dotnet build", false)]
    public async Task A_run_names_what_a_dotnet_launch_profile_sets_over_it(string command, bool warned)
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var folder = Directory.CreateDirectory(Path.Combine(_harness.Directory, "web", "Properties")).Parent!.FullName;
        File.WriteAllText(
            Path.Combine(folder, "Properties", "launchSettings.json"),
            """{"profiles":{"http":{"commandName":"Project","environmentVariables":{"TOKEN":"local","ASPNETCORE_ENVIRONMENT":"Development"}}}}""");
        _harness.WorkingDirectory = folder;

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, _harness.Run(["run", "--vault", _harness.VaultPath, "dev", "--", .. command.Split(' ')]));
        }

        Assert.Equal(warned, _harness.Err.Contains("dotnet run takes TOKEN from Properties/launchSettings.json", StringComparison.Ordinal));
    }

    /// <summary>keypaste, in a zsh, in iTerm.</summary>
    private sealed class Terminal : IProcessTree
    {
        public ProcessFacts? Of(int pid) => pid switch
        {
            500 => new(500, "/usr/local/bin/keypaste", 400, 300),
            400 => new(400, "/bin/zsh", 200, 200),
            200 => new(200, "/Applications/iTerm.app/Contents/MacOS/iTerm2", 1, 100),
            _ => null,
        };
    }

    [Fact]
    public async Task A_plain_run_the_holder_refuses_starts_nothing_and_asks_no_password()
    {
        await using var owner = Owner(ApprovalAnswer.Denied);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(ExitCode.Refused, Run());
        }

        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Contains("said no", _harness.Err, StringComparison.Ordinal);
        Assert.Single(owner.AuditLines());
    }

    [Fact]
    public void With_nothing_holding_the_vault_a_plain_run_opens_it_with_the_master_password()
    {
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(0, Run());

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
        Assert.DoesNotContain("answer in its prompt", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// An app that is there and turns the run away may have the vault, unlocked or locked, so the password is never asked here and no
    /// app is started, and the refusal names the flag by which the person may still choose to type it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_the_app_out_of_reach_a_plain_run_is_refused_and_never_asks_for_a_password_T7(bool unlocked)
    {
        _harness.Prompt.SecretPrompts.Clear();
        _harness.Prompt.Enqueue(_master);
        using var starter = new FakeAppStarter(() => null);
        _harness.App = starter;
        using var claim = unlocked ? Hold(OwnerKind.DesktopApp) : null;
        using var app = new RefusingPipe(unlocked ? _pipe : LockedName);

        _harness.AssertExit(ExitCode.InternalError, Run());

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.Prompt.SecretPrompts);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Equal(0, starter.Starts);
        Assert.Contains($"keypaste run: can't reach the keypaste app, which may have {_harness.VaultPath} open; run this again with --no-session to type the password here, so nothing was started", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_the_app_out_of_reach_no_session_still_opens_the_vault_here(bool unlocked)
    {
        _harness.Prompt.Enqueue(_master);
        using var claim = unlocked ? Hold(OwnerKind.DesktopApp) : null;
        using var app = new RefusingPipe(unlocked ? _pipe : LockedName);

        _harness.AssertExit(0, Run("--no-session"));

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
    }

    /// <summary>An app that holds the vault and isn't listening may have it open, so the run asks for no password unless told to.</summary>
    [Fact]
    public void With_the_vault_held_by_an_app_that_is_not_listening_a_plain_run_says_so_and_asks_no_password()
    {
        _harness.Prompt.Enqueue(_master);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(ExitCode.InternalError, Run());
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains($"can't reach the keypaste app, which may have {_harness.VaultPath} open; run this again with --no-session", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>Neither a dead socket where a locked app listens nor a name that can't be read makes a held vault one nobody has.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_held_vault_with_a_dead_socket_or_an_unreadable_name_asks_no_password(bool deadSocket, bool unreadable)
    {
        _harness.Prompt.Enqueue(_master);

        using (var held = Hold(OwnerKind.DesktopApp))
        using (deadSocket ? new LeftSocket(LockedName) : null)
        {
            if (unreadable)
            {
                File.WriteAllText(Path.Combine(KeypasteHome.Resolve(_harness.Directory), VaultClaim.DirectoryName, held.Vault.Key + ".owner"), string.Empty);
            }

            _harness.AssertExit(ExitCode.InternalError, Run());
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains("can't reach the keypaste app", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>An app that takes the connection and says nothing is no closed app, whether or not it holds the vault, which a locked one doesn't, so the run asks for no password unless told to.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_an_app_that_never_answers_a_plain_run_says_so_and_asks_no_password_T7(bool holds)
    {
        _harness.Prompt.Enqueue(_master);

        using (holds ? Hold(OwnerKind.DesktopApp) : null)
        using (new NamedPipeServerStream(LockedName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            _harness.AssertExit(ExitCode.InternalError, Run());
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains($"can't reach the keypaste app, which may have {_harness.VaultPath} open; run this again with --no-session", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A killed app leaves its name behind and its claim is let go of, so it is no holder.</summary>
    [Fact]
    public void The_name_a_killed_app_left_leaves_a_plain_run_to_the_master_password()
    {
        _harness.Prompt.Enqueue(_master);
        var held = Hold(OwnerKind.DesktopApp);
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        var name = Path.Combine(home, VaultClaim.DirectoryName, held.Vault.Key + ".owner");
        var left = File.ReadAllText(name);
        held.Dispose();
        File.WriteAllText(name, left);
        using var socket = OperatingSystem.IsWindows() ? null : new LeftSocket(LockedName);

        _harness.AssertExit(0, Run());

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
    }

    /// <summary>An app that answers as locked and keeps the vault, listening for no wait, is open, so the run asks for no password unless told to.</summary>
    [Fact]
    public async Task A_holder_that_answers_as_locked_and_keeps_the_vault_refuses_a_plain_run_and_asks_no_password_T7()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        owner.Lifetime.End();
        _harness.Prompt.Enqueue(_master);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(ExitCode.InternalError, Run());
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains($"the keypaste app still has {_harness.VaultPath}; unlock it there and run this again, or use --no-session to type the password here, so nothing was started", _harness.Err, StringComparison.Ordinal);
        Assert.Null(owner.Channel.Last);
    }

    /// <summary>Just after a lock the app still saves and may not listen for waits yet, so the run gives it a moment and then waits on its unlock screen.</summary>
    [Fact]
    public async Task A_holder_that_listens_a_moment_after_it_answers_as_locked_has_a_plain_run_wait_on_its_unlock_screen_T7()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        owner.Lifetime.End();
        _harness.Prompt.Enqueue(_master);
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock);
        using var held = Hold(OwnerKind.DesktopApp);

        var running = Task.Run(Run0, TestContext.Current.CancellationToken);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.False(running.IsCompleted, "the run ended before the app listened");
        using var app = LockedApp(waiting, _ => clock.Advance(WaitingToUnlock.Expiry));

        _harness.AssertExit(ExitCode.InternalError, await running);

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains("waiting up to 45 s", _harness.Err, StringComparison.Ordinal);

        int Run0() => Run();
    }

    /// <summary>An app that answers as locked and then lets the vault go, listening nowhere, has quit, so the run asks for the password here.</summary>
    [Fact]
    public async Task A_holder_that_answers_as_locked_and_then_quits_leaves_a_plain_run_to_the_master_password()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        owner.Lifetime.End();
        _harness.Prompt.Enqueue(_master);
        var held = Hold(OwnerKind.DesktopApp);

        var running = Task.Run(Run0, TestContext.Current.CancellationToken);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        held.Dispose();

        _harness.AssertExit(0, await running);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);

        int Run0() => Run();
    }

    [Fact]
    public async Task No_session_opens_the_vault_here_even_while_the_holder_answers()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _harness.Prompt.Enqueue(_master);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, Run("--no-session"));
        }

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal(_value, _harness.ProcessLauncher.Environment["TOKEN"]);
        Assert.Null(owner.Channel.Last);
        Assert.Empty(owner.AuditLines());
    }

    [Fact]
    public void Session_and_no_session_together_are_a_usage_error()
    {
        _harness.AssertExit(ExitCode.UsageError, Run("--session", "--no-session"));

        Assert.Contains("pass one of them", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.ProcessLauncher.Started);
    }

    /// <summary>Item references resolve only in a vault opened here, so the holder is not asked and the run says why it asks for the password.</summary>
    [Fact]
    public async Task A_reference_file_the_holder_cannot_be_asked_for_opens_the_vault_here()
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = "gh-token" });
            vault.Save();
        }

        _harness.WorkingDirectory = _harness.Directory;
        var file = Path.Combine(_harness.Directory, "refs.env");
        File.WriteAllText(file, "API_TOKEN=kp://dev/dev/TOKEN\nGH=kp:///work/github\n");
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _harness.Prompt.Enqueue(_master);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, _harness.Run("run", "--env-file", file, "--vault", _harness.VaultPath, "--", "deploy"));
        }

        Assert.Contains("can't be asked for this run, so the vault is opened here: item references", _harness.Err, StringComparison.Ordinal);
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Equal("gh-token", _harness.ProcessLauncher.Environment["GH"]);
        Assert.Null(owner.Channel.Last);
    }
}
