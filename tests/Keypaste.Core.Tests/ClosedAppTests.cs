using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A request that finds keypaste closed starts the app installed with it once, waits for it to listen at the vault's unlock and then
/// waits there as a row (S-0008c); a command installed alone starts nothing, a running app is never started again, starts are limited
/// to one every 30 seconds per requester kind and vault, and a start that fails or never opens refuses with its reason (law 7).
/// </summary>
[Trait("Level", "Integration")]
public sealed class ClosedAppTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-closed-app-").FullName;
    private readonly ManualClock _clock = new();
    private readonly ManualClock _appClock = new();
    private readonly VaultIdentity _vault;
    private readonly string _name;
    private readonly WaitingToUnlock _waiting;

    public ClosedAppTests()
    {
        _vault = VaultIdentity.Of(_home, Path.Combine(_home, "vault.kdbx"));
        _name = LockedAppEndpoint.NameFor(_vault);
        _waiting = new WaitingToUnlock(_appClock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task With_no_app_installed_beside_it_a_request_starts_nothing_and_is_no_app_as_before()
    {
        var outcome = await UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", _clock, null, null, Token);

        Assert.Equal((UnlockHoldOutcome.NoApp, string.Empty), outcome);
    }

    [Fact]
    public async Task The_app_beside_it_is_started_once_and_the_request_waits_on_its_unlock_screen_until_the_vault_opens()
    {
        using var app = new FakeAppStarter(Listen);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var waiting = UnlockHold.WaitAsync(_name, UnlockWaitKind.Terminal, "terminal", "run npm test", TimeProvider.System, held.SetResult, new ClosedAppStart(Closed(app, TimeProvider.System), _vault.Path), Token);
        await held.Task.WaitAsync(_wait, Token);

        Assert.Equal([_vault.Path], app.Vaults);
        Assert.Equal("run npm test", Assert.Single(_waiting.Waiting).Asked);
        Assert.False(waiting.IsCompleted, "the requester went on before the unlock");

        _waiting.Unlocked(_vault.Path);
        Assert.Equal((UnlockHoldOutcome.Unlocked, string.Empty), await waiting.WaitAsync(_wait, Token));
    }

    [Fact]
    public async Task Repeated_requests_start_the_app_at_most_once_every_30_seconds_per_requester_kind_and_vault_T81()
    {
        using var app = new FakeAppStarter(() => null, fails: "it quit at once");
        var closed = Closed(app, _clock);

        Assert.Equal(ClosedAppOutcome.Failed, (await closed.StartAsync([_name], "agent:" + _name, _vault.Path, Token)).Outcome);
        Assert.Equal(1, app.Starts);

        // Again at once, as in a loop: nothing is started, and the request waits out the first start's time, then is refused.
        var again = closed.StartAsync([_name], "agent:" + _name, _vault.Path, Token);
        await AdvanceUntilAsync(again, ClosedApp.AppearsWithin);
        var (outcome, reason) = await again;
        Assert.Equal(ClosedAppOutcome.Failed, outcome);
        Assert.Contains("did not open", reason, StringComparison.Ordinal);
        Assert.Equal(1, app.Starts);

        // Once 30 seconds have passed it may start again, and another kind of requester was never held back by this one's start.
        Assert.True(_clock.GetUtcNow() - new ManualClock().GetUtcNow() >= ClosedApp.StartsAtMostEvery);
        await closed.StartAsync([_name], "agent:" + _name, _vault.Path, Token);
        Assert.Equal(2, app.Starts);
        await closed.StartAsync([_name], "terminal:" + _name, _vault.Path, Token);
        Assert.Equal(3, app.Starts);
    }

    [Fact]
    public void While_a_failed_start_holds_back_the_next_a_requester_that_does_not_wait_is_refused_T7()
    {
        using var app = new FakeAppStarter(() => null, fails: "it quit at once");
        var closed = Closed(app, _clock);

        Assert.Equal(ClosedAppOutcome.Failed, closed.StartWithoutWaiting("browser:" + _name, _vault.Path).Outcome);
        _clock.Advance(ClosedApp.StartsAtMostEvery - TimeSpan.FromSeconds(1));
        var (outcome, reason) = closed.StartWithoutWaiting("browser:" + _name, _vault.Path);

        Assert.Equal(ClosedAppOutcome.Failed, outcome);
        Assert.Contains("could not be started", reason, StringComparison.Ordinal);
        Assert.Equal(1, app.Starts);

        _clock.Advance(TimeSpan.FromSeconds(1));
        closed.StartWithoutWaiting("browser:" + _name, _vault.Path);
        Assert.Equal(2, app.Starts);
    }

    [Fact]
    public void A_start_under_way_or_done_answers_a_requester_that_does_not_wait_as_started()
    {
        ClosedApp? closed = null;
        ClosedAppOutcome? meanwhile = null;
        using var app = new FakeAppStarter(() =>
        {
            meanwhile = closed!.StartWithoutWaiting("browser:" + _name, _vault.Path).Outcome;
            return null;
        });
        closed = Closed(app, _clock);

        Assert.Equal(ClosedAppOutcome.Started, closed.StartWithoutWaiting("browser:" + _name, _vault.Path).Outcome);
        Assert.Equal(ClosedAppOutcome.Started, meanwhile);
        Assert.Equal(ClosedAppOutcome.Started, closed.StartWithoutWaiting("browser:" + _name, _vault.Path).Outcome);
        Assert.Equal(1, app.Starts);
    }

    [Fact]
    public async Task A_start_under_way_is_waited_on_and_not_repeated()
    {
        using var app = new FakeAppStarter(() => null);
        var closed = Closed(app, _clock);

        var first = closed.StartAsync([_name], "agent:" + _name, _vault.Path, Token);
        await Eventually.HoldsAsync(() => app.Starts == 1, _wait, "the first request started no app");
        var second = closed.StartAsync([_name], "agent:" + _name, _vault.Path, Token);

        using (Listen())
        {
            _clock.Advance(ClosedApp.Poll);
            Assert.Equal(ClosedAppOutcome.Appeared, (await first.WaitAsync(_wait, Token)).Outcome);
            Assert.Equal(ClosedAppOutcome.Appeared, (await second.WaitAsync(_wait, Token)).Outcome);
        }

        Assert.Equal(1, app.Starts);
    }

    [Fact]
    public async Task A_start_that_fails_refuses_the_request_with_the_reason_T7()
    {
        using var app = new FakeAppStarter(Listen, fails: "no such file");

        var (outcome, reason) = await UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", _clock, null, new ClosedAppStart(Closed(app, _clock), _vault.Path), Token);

        Assert.Equal(UnlockHoldOutcome.StartFailed, outcome);
        Assert.Equal("keypaste could not be started: no such file", reason);
        Assert.Empty(_waiting.Waiting);
    }

    [Fact]
    public async Task An_app_already_running_is_never_started_again()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        using (claim.Listen(() => Task.CompletedTask, _ => { }))
        {
            Assert.True(AppClaim.IsHeld(_home), "a running app's claim did not read as held");

            using var app = new FakeAppStarter(Listen);

            Assert.Equal((ClosedAppOutcome.NotStarted, string.Empty), await Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token));
            Assert.Equal(0, app.Starts);
        }
    }

    [Fact]
    public async Task A_claim_held_without_listening_as_keypaste_uninstall_holds_it_starts_nothing_and_the_mark_it_leaves_ends_the_wait_T81()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows' claim can't be looked at without taking it");

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            Assert.False(AppClaim.IsHeld(_home), "a claim nobody listens on read as an app running");
            Assert.True(AppClaim.IsTaken(_home), "a claim nobody listens on read as not taken");

            using var app = new FakeAppStarter(Listen);
            var waiting = Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token);
            Assert.False(waiting.IsCompleted, "the request did not wait on the claim's holder");

            UninstalledMark.Leave(_home, _clock.GetUtcNow());
            await AdvanceUntilAsync(waiting, ClosedApp.AppearsWithin);

            Assert.Equal((ClosedAppOutcome.NotStarted, UninstalledMark.Reason), await waiting);
            Assert.Equal(0, app.Starts);
        }
    }

    [Fact]
    public async Task A_claim_held_by_an_app_still_starting_is_waited_on_and_no_second_app_is_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows' claim can't be looked at without taking it");

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            using var app = new FakeAppStarter(Listen);
            var waiting = Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token);

            using (Listen())
            {
                await AdvanceUntilAsync(waiting, ClosedApp.AppearsWithin);
                Assert.Equal(ClosedAppOutcome.Appeared, (await waiting).Outcome);
            }

            Assert.Equal(0, app.Starts);
        }
    }

    // An uninstall that ended unfinished lets the claim go with no mark, so keypaste is closed and is started as such.
    [Fact]
    public async Task A_claim_let_go_without_listening_or_a_mark_is_followed_by_a_start_as_for_keypaste_closed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows' claim can't be looked at without taking it");

        using var app = new FakeAppStarter(Listen);
        Task<(ClosedAppOutcome Outcome, string Reason)> waiting;

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            waiting = Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token);
            Assert.False(waiting.IsCompleted, "the request did not wait on the claim's holder");
            Assert.Equal(0, app.Starts);
        }

        await AdvanceUntilAsync(waiting, ClosedApp.AppearsWithin);

        Assert.Equal((ClosedAppOutcome.Appeared, string.Empty), await waiting);
        Assert.Equal(1, app.Starts);
    }

    [Fact]
    public async Task A_claim_held_without_listening_until_the_wait_ends_says_keypaste_was_not_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows' claim can't be looked at without taking it");

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            using var app = new FakeAppStarter(Listen);
            var waiting = Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token);

            await AdvanceUntilAsync(waiting, ClosedApp.AppearsWithin);

            Assert.Equal((ClosedAppOutcome.Failed, "keypaste was not started: another keypaste process held its home for 45 seconds without opening at this vault's unlock"), await waiting);
            Assert.Equal(0, app.Starts);
        }
    }

    // A claim file the look can't read, here one nobody may open, is no holder: the app is started as before the look.
    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task A_claim_whose_lock_cannot_be_looked_at_is_not_taken_so_the_app_is_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows' claim can't be looked at without taking it");

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        claim.Dispose();
        var claimFile = Directory.GetFiles(Path.Combine(_home, VaultClaim.DirectoryName), AppClaim.FileName).Single();
        File.SetUnixFileMode(claimFile, UnixFileMode.None);

        try
        {
            Assert.False(AppClaim.IsTaken(_home), "a look that could not tell read as a holder");
            using var app = new FakeAppStarter(Listen);

            var waiting = Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token);
            await AdvanceUntilAsync(waiting, ClosedApp.AppearsWithin);

            Assert.Equal((ClosedAppOutcome.Appeared, string.Empty), await waiting);
            Assert.Equal(1, app.Starts);
        }
        finally
        {
            File.SetUnixFileMode(claimFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Theory]
    [InlineData(0, 0, "Free")]
    [InlineData(-1, 35, "Held")]
    [InlineData(-1, 13, "Held")]
    [InlineData(-1, 9, "Unknown")]
    public void Only_the_errors_a_held_lock_gives_read_as_held_on_a_Mac(int result, int error, string expected) =>
        Assert.Equal(expected, ClaimLook.FromTest(result, error).ToString());

    [Fact]
    public async Task After_an_uninstall_a_request_starts_nothing_and_is_no_app_saying_keypaste_was_uninstalled_until_the_mark_is_cleared_T81()
    {
        UninstalledMark.Leave(_home, _clock.GetUtcNow());
        using var app = new FakeAppStarter(Listen);
        var closed = new ClosedAppStart(Closed(app, _clock), _vault.Path);

        var outcome = await UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", _clock, null, closed, Token);

        Assert.Equal((UnlockHoldOutcome.NoApp, UninstalledMark.Reason), outcome);
        Assert.Equal(0, app.Starts);

        UninstalledMark.Clear(_home);
        Assert.Equal(ClosedAppOutcome.Appeared, (await closed.App.StartAsync([_name], "agent:" + _name, _vault.Path, Token)).Outcome);
        Assert.Equal(1, app.Starts);
    }

    // Help › Uninstall keypaste… with nothing to remove leaves the mark while the app keeps running.
    [Fact]
    public async Task A_running_app_beside_the_mark_starts_nothing_and_says_nothing_of_an_uninstall_T81()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        using (claim.Listen(() => Task.CompletedTask, _ => { }))
        {
            UninstalledMark.Leave(_home, _clock.GetUtcNow());
            using var app = new FakeAppStarter(Listen);

            Assert.Equal((ClosedAppOutcome.NotStarted, string.Empty), await Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token));
            Assert.Equal(0, app.Starts);
        }
    }

    [Fact]
    public async Task A_socket_file_a_crashed_app_left_does_not_read_as_an_app_running_so_the_app_is_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a Windows pipe ends with its app, so no file is left behind");

        // The endpoint's socket file is there, and nothing holds the home's claim, as after a crash.
        var socket = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + AppClaim.EndpointFor(_home));
        File.WriteAllBytes(socket, []);

        try
        {
            Assert.True(Messages.Ipc.ApproverEndpoint.MayListen(AppClaim.EndpointFor(_home)), "the leftover socket file was not found");
            Assert.False(AppClaim.IsHeld(_home), "a leftover socket file read as an app running");

            using var app = new FakeAppStarter(Listen);
            Assert.Equal(ClosedAppOutcome.Appeared, (await Closed(app, _clock).StartAsync([_name], "agent:" + _name, _vault.Path, Token)).Outcome);
            Assert.Equal(1, app.Starts);
        }
        finally
        {
            File.Delete(socket);
        }
    }

    [Fact]
    public async Task A_socket_a_crashed_app_left_at_the_unlock_is_no_app_so_the_request_waits_for_the_one_started()
    {
        using var left = new LeftSocket(_name);
        using var app = new FakeAppStarter(() => null);

        var waiting = Closed(app, TimeProvider.System).StartAsync([_name], "agent:" + _name, _vault.Path, Token);
        Assert.False(waiting.IsCompleted, "the socket left behind was taken for the app that was started");
        Assert.Equal(1, app.Starts);

        using (Listen())
        {
            Assert.Equal((ClosedAppOutcome.Appeared, string.Empty), await waiting.WaitAsync(_wait, Token));
        }
    }

    [Fact]
    public async Task A_look_while_the_app_takes_its_claim_never_makes_the_claim_fail()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows looks only at the pipe, never at the claim");

        // The endpoint's file is there, so each look reaches the claim, as while an app is starting.
        var socket = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + AppClaim.EndpointFor(_home));
        File.WriteAllBytes(socket, []);
        using var stop = new CancellationTokenSource();
        var looks = 0;

        try
        {
            var looking = Task.Run(
                () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        _ = AppClaim.IsHeld(_home);
                        Interlocked.Increment(ref looks);
                    }
                },
                Token);

            await Eventually.HoldsAsync(() => Volatile.Read(ref looks) > 0, _wait, "the look never ran");

            for (var claimed = 0; claimed < 2000; claimed++)
            {
                Assert.True(AppClaim.TryAcquire(_home, out var claim), $"claim {claimed} failed while a look ran, after {Volatile.Read(ref looks)} looks");
                Assert.True(AppClaim.IsHeld(_home), $"claim {claimed} did not read as held");
                claim.Dispose();
            }

            await stop.CancelAsync();
            await looking.WaitAsync(_wait, Token);
        }
        finally
        {
            File.Delete(socket);
        }
    }

    [Fact]
    public void Linuxs_lock_list_names_a_claim_only_by_a_flock_write_lock_held_on_its_device_and_inode()
    {
        string[] locks =
        [
            "1: POSIX  ADVISORY  WRITE 4321 08:02:1234 0 EOF",
            "2: FLOCK  ADVISORY  WRITE 1234 08:02:999 0 EOF",
            "3: -> FLOCK  ADVISORY  WRITE 5555 08:02:1234 0 EOF",
            "4: FLOCK  ADVISORY  READ  1234 08:02:1234 0 EOF",
        ];

        Assert.Equal(ClaimState.Free, ClaimLook.StateIn(locks, 8, 2, 1234));
        Assert.Equal(ClaimState.Held, ClaimLook.StateIn([.. locks, "5: FLOCK  ADVISORY  WRITE 1234 08:02:1234 0 EOF"], 8, 2, 1234));
    }

    /// <summary>btrfs, Fedora's default, gives stat a device of its own for each subvolume, and the lock list names the file system's.</summary>
    [Fact]
    public void A_lock_on_the_claims_inode_under_another_device_leaves_it_unknown_never_free()
    {
        const string other = "5: FLOCK  ADVISORY  WRITE 1234 00:1e:1234 0 EOF";
        const string own = "6: FLOCK  ADVISORY  WRITE 1234 00:21:1234 0 EOF";

        Assert.Equal(ClaimState.Unknown, ClaimLook.StateIn([other], 0, 0x21, 1234));
        Assert.Equal(ClaimState.Held, ClaimLook.StateIn([other, own], 0, 0x21, 1234));
        Assert.Equal(ClaimState.Unknown, ClaimLook.StateInReads(new Queue<string[]>([[], [other], [], []]).Dequeue, 0, 0x21, 1234));
        Assert.Equal(ClaimState.Held, ClaimLook.StateInReads(new Queue<string[]>([[other], [own], [], []]).Dequeue, 0, 0x21, 1234));
    }

    [Fact]
    public void A_lock_one_read_of_a_churned_lock_list_shows_is_held_though_the_other_reads_missed_it()
    {
        const string held = "1: FLOCK  ADVISORY  WRITE 1234 08:02:1234 0 EOF";
        string[] missed = ["1: FLOCK  ADVISORY  WRITE 1234 08:02:999 0 EOF"];
        var reads = new Queue<string[]>([missed, missed, [held], [held]]);

        Assert.Equal(ClaimState.Held, ClaimLook.StateInReads(reads.Dequeue, 8, 2, 1234));
        Assert.Equal(ClaimState.Free, ClaimLook.StateInReads(() => missed, 8, 2, 1234));
    }

    // Other programs' locks can hide a held one from every read of the list, so a claim's holder is found without it.
    [Fact]
    public void A_claim_that_every_read_of_Linuxs_lock_list_misses_still_reads_as_taken_until_it_is_let_go()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "only Linux reads the claim from /proc/locks");

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            Assert.True(AppClaim.IsTaken(_home, () => []), "a held claim read as not taken while every read missed its lock");
            Assert.True(AppClaim.IsTaken(_home, () => []), "a look at a held claim took its mark away");
        }

        Assert.False(AppClaim.IsTaken(_home), "a claim let go of read as taken");
    }

    // A program being started holds a copy of each of this process's handles until it runs.
    [Fact]
    public void A_claim_let_go_of_reads_as_free_though_a_copy_of_its_handle_is_still_open()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "only Linux marks a claim beside its lock");

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            var handle = Directory.GetFiles("/proc/self/fd").Single(file => new FileInfo(file).LinkTarget?.EndsWith($"{Path.GetFileName(_home)}/{VaultClaim.DirectoryName}/{AppClaim.FileName}", StringComparison.Ordinal) == true);
            using var copy = new Microsoft.Win32.SafeHandles.SafeFileHandle(dup(int.Parse(Path.GetFileName(handle), System.Globalization.CultureInfo.InvariantCulture)), ownsHandle: true);
            Assert.False(copy.IsInvalid, "the claim's handle was not copied");

            claim.Dispose();

            Assert.False(AppClaim.IsTaken(_home), "a claim let go of read as taken");
        }
    }

    // A claim without the mark is one an earlier keypaste holds, found in the lock list alone. The wait for a claim's holder starts
    // again, with a new deadline, at each read that finds the claim not taken (run 48592842157).
    [Fact]
    public void An_earlier_keypastes_claim_held_while_reads_of_Linuxs_lock_list_miss_it_still_reads_as_taken()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "only Linux reads the claim from /proc/locks");

        var folder = Path.Combine(_home, VaultClaim.DirectoryName);
        HomeFiles.CreateOwnerOnlyFolder(folder);
        using (HomeFiles.Hold(Path.Combine(folder, AppClaim.FileName)))
        {
            var others = ClaimLook.ReadLockList().Where(line => !line.Contains(" FLOCK ", StringComparison.Ordinal)).ToArray();
            var reads = 0;

            Assert.True(AppClaim.IsTaken(_home, () => ++reads <= 2 ? others : ClaimLook.ReadLockList()), "a held claim read as not taken while reads missed its lock");
        }
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "dup", ExactSpelling = true, SetLastError = true)]
    private static extern int dup(int descriptor);

    private ClosedApp Closed(FakeAppStarter app, TimeProvider clock) => new(app, _home, clock);

    private LockedAppEndpoint Listen() => LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _appClock);

    // Moves the requester's clock a poll at a time, so its wait sees each step, until it ends or the span has passed.
    private async Task AdvanceUntilAsync(Task waiting, TimeSpan span)
    {
        for (var moved = TimeSpan.Zero; moved <= span && !waiting.IsCompleted; moved += ClosedApp.Poll)
        {
            _clock.Advance(ClosedApp.Poll);
            await Task.Yield();
        }

        await waiting.WaitAsync(_wait, Token);
    }
}
