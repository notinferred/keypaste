using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Internal;
using Keypaste.Core.Ipc;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A lock closes the vault for everyone at once, and the change already being saved then still reaches the file: its save finishes on the
/// copy nobody can reach any more, for at most ten seconds, and the key goes with it. One that waits for another save in this process to end is
/// being saved too; a change of the same vault not yet begun is refused.
/// </summary>
/// <remarks>Alone, because the save gate is the whole process's and some of these tests hold it.</remarks>
[Collection(nameof(SaveGateHeld))]
[Trait("Level", "Integration")]
public sealed class LockDuringASaveTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(10);
    private static readonly EntryName _example = new(string.Empty, "example");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("move", nameof(VaultLockReason.Manual), "making")]
    [InlineData("tag", nameof(VaultLockReason.Manual), "making")]
    [InlineData("variable", nameof(VaultLockReason.Manual), "making")]
    [InlineData("import", nameof(VaultLockReason.Manual), "making")]
    [InlineData("move", nameof(VaultLockReason.Manual), "writing")]
    [InlineData("tag", nameof(VaultLockReason.Manual), "writing")]
    [InlineData("variable", nameof(VaultLockReason.Manual), "writing")]
    [InlineData("import", nameof(VaultLockReason.Manual), "writing")]
    [InlineData("tag", nameof(VaultLockReason.Requested), "making")]
    [InlineData("tag", nameof(VaultLockReason.Requested), "writing")]
    [InlineData("tag", nameof(VaultLockReason.Manual), "waiting")]
    [InlineData("import", nameof(VaultLockReason.Manual), "waiting")]
    [InlineData("tag", nameof(VaultLockReason.Shutdown), "waiting")]
    [InlineData("tag", nameof(VaultLockReason.Idle), "making")]
    [InlineData("tag", nameof(VaultLockReason.Closed), "making")]
    [InlineData("tag", nameof(VaultLockReason.Slept), "making")]
    [InlineData("tag", nameof(VaultLockReason.ScreenLocked), "making")]
    [InlineData("tag", nameof(VaultLockReason.Shutdown), "making")]
    [InlineData("import", nameof(VaultLockReason.Shutdown), "writing")]
    public async Task The_vault_closes_at_once_and_the_change_being_saved_reaches_the_file(string kind, string reason, string at)
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        session.Write(vault => { vault.AddEntry(new VaultEntry { GroupPath = "moved", Title = "there", Password = "x" }); return true; }, _ => true);
        var copy = session.Unlocked!;
        using var held = Held.At(copy, at);
        var saving = Change(session, kind);
        held.WaitUntilReached();
        var queued = session.WriteAsync(vault => vault.AddTag(_example, "second"), added => added);

        var locking = session.LockAsync(Enum.Parse<VaultLockReason>(reason));

        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open while the change was being saved");
        Assert.Null(session.Read().Vault);
        Assert.Null(session.Lifetime);
        Assert.False(saving.IsCompleted);
        Assert.False(session.KeyDropped.IsCompleted);

        held.Release();
        await locking.WaitAsync(_wait, Token);
        Assert.Equal(WriteOutcome.Saved, await saving.WaitAsync(_wait, Token));
        Assert.Equal(WriteOutcome.Locked, (await queued.WaitAsync(_wait, Token)).Outcome);
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Throws<ObjectDisposedException>(() => copy.ReadUses());

        await session.LockFinished.WaitAsync(_wait, Token);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.True(Holds(file, kind), "the file does not hold the change");
        Assert.DoesNotContain("second", file.Tags(new EntryName(kind == "move" ? "moved" : string.Empty, "example")) ?? []);
    }

    /// <summary>A save that never ends keeps the key no longer than the limit, then writes nothing, however late it goes on.</summary>
    [Theory]
    [InlineData("tag", "waiting")]
    [InlineData("import", "waiting")]
    [InlineData("tag", "making")]
    [InlineData("tag", "writing")]
    [InlineData("import", "making")]
    [InlineData("import", "writing")]
    public async Task After_ten_seconds_the_key_goes_and_the_late_save_writes_nothing(string kind, string at)
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = Opened(fixture, clock);
        var copy = session.Unlocked!;
        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        using var held = Held.At(copy, at);
        var saving = Change(session, kind);
        held.WaitUntilReached();

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        clock.Advance(_limit - TimeSpan.FromSeconds(1));
        Assert.False(session.KeyDropped.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Throws<ObjectDisposedException>(() => copy.ReadUses());

        held.Release();
        Assert.Equal(WriteOutcome.Locked, await saving.WaitAsync(_wait, Token));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path_, Token));
        Assert.Empty(Directory.GetFiles(fixture.Home, "*.tmp"));
    }

    [Fact]
    public async Task The_key_goes_once_a_save_that_failed_has_ended()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        var copy = session.Unlocked!;
        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        using var held = Held.At(copy, "making", new VaultException("There is not enough space on the disk."));
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        held.WaitUntilReached();

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        Assert.False(session.KeyDropped.IsCompleted);
        held.Release();

        var write = await saving.WaitAsync(_wait, Token);
        Assert.Equal(WriteOutcome.Failed, write.Outcome);
        Assert.Contains("not enough space", write.Reason, StringComparison.Ordinal);
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Throws<ObjectDisposedException>(() => copy.ReadUses());
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path_, Token));
    }

    /// <summary>A save another program's save overtakes while the vault is locked replaces nothing: that program's save stays and the change is refused as locked.</summary>
    [Fact]
    public async Task Another_programs_save_meanwhile_stays_and_the_change_is_refused()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var held = Held.At(session.Unlocked!, "making");
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        held.WaitUntilReached();

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        AnotherProgramSaves(fixture);
        var theirs = await File.ReadAllBytesAsync(fixture.Path_, Token);
        held.Release();

        Assert.Equal(WriteOutcome.Locked, (await saving.WaitAsync(_wait, Token)).Outcome);
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Equal(theirs, await File.ReadAllBytesAsync(fixture.Path_, Token));
    }

    /// <summary>An unlock of the same vault, in its own session or another, waits for the save to finish and opens what it wrote.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unlock_meanwhile_waits_and_opens_the_file_with_the_change(bool elsewhere)
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var other = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        var unlocks = elsewhere ? other : session;
        using var held = Held.At(session.Unlocked!, "making");
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        held.WaitUntilReached();
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);

        var unlocking = Task.Run(() => Unlock(unlocks, fixture), Token);
        await Task.Delay(300, Token);
        Assert.False(unlocking.IsCompleted, "the unlock did not wait for the save");
        held.Release();

        Assert.Equal(UnlockOutcome.Opened, await unlocking.WaitAsync(_wait, Token));
        Assert.Equal(WriteOutcome.Saved, (await saving.WaitAsync(_wait, Token)).Outcome);
        Assert.Contains("changed", unlocks.Unlocked!.Tags(_example)!);
    }

    /// <summary>An unlock that goes on after the limit owns the file: the save it left behind writes nothing over it.</summary>
    [Fact]
    public async Task An_unlock_after_the_limit_is_never_overwritten_by_the_save_it_left_behind()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home) { LockSaveWait = TimeSpan.FromMilliseconds(200) };
        Assert.Equal(UnlockOutcome.Opened, Unlock(session, fixture));
        using var held = Held.At(session.Unlocked!, "writing");
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "late"), added => added);
        held.WaitUntilReached();
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);

        Assert.Equal(UnlockOutcome.Opened, await Task.Run(() => Unlock(session, fixture), Token).WaitAsync(_wait, Token));
        Assert.True(session.KeyDropped.IsCompleted, "the locked copy kept its key beside the open one");
        var since = session.WriteAsync(vault => vault.AddTag(_example, "since"), added => added);
        held.Release();

        Assert.Equal(WriteOutcome.Locked, (await saving.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(WriteOutcome.Saved, (await since.WaitAsync(_wait, Token)).Outcome);
        Assert.False(session.TakeUsesNotSaved());
        session.Lock(VaultLockReason.Manual);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.Equal(["since"], file.Tags(_example));
    }

    /// <summary>A merge writing another program's save together with the person's change counts as that change's save.</summary>
    [Fact]
    public async Task A_change_whose_merge_is_being_saved_reaches_the_file()
    {
        await using var app = await Served.StartAsync();
        var session = app.Authority.Session;
        AnotherProgramSaves(app.Fixture);
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var copy = session.Unlocked!;
        copy.AddBeforeEachSave(vault =>
        {
            if (!ReferenceEquals(vault, copy))
            {
                reached.Set();
                release.Wait(_wait);
            }

            return false;
        });

        var saving = session.WriteAsync(vault => vault.AddTag(_example, "mine"), added => added);
        Assert.True(reached.Wait(_wait, Token), "the merge never saved");
        var locking = session.LockAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open while the merge was being saved");
        release.Set();
        await locking.WaitAsync(_wait, Token);

        Assert.Equal(WriteOutcome.Saved, (await saving.WaitAsync(_wait, Token)).Outcome);
        await session.LockFinished.WaitAsync(_wait, Token);
        using var file = ClaimedVault.Open(app.Fixture.Path_, TempVault.Password);
        Assert.Contains("mine", file.Tags(_example)!);
        Assert.NotNull(file.Find(new EntryName(string.Empty, "theirs")));
    }

    /// <summary>A change an agent or a terminal asked for finishes too, and its answer reaches them; nothing else asked meanwhile is served.</summary>
    [Theory]
    [InlineData("agent", "making")]
    [InlineData("agent", "writing")]
    [InlineData("terminal", "making")]
    [InlineData("terminal", "writing")]
    [InlineData("agent", "waiting")]
    [InlineData("terminal", "waiting")]
    public async Task A_change_asked_over_a_connection_is_saved_and_answered(string kind, string at)
    {
        await using var app = await Served.StartAsync();
        await using var second = await app.ConnectAsync();
        var session = app.Authority.Session;
        using var held = Held.At(session.Unlocked!, at);
        var asking = app.AskAsync(kind);
        held.WaitUntilReached();

        var locking = session.LockAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open while the change was being saved");
        Assert.Null(await app.TryReadAsync(second));
        Assert.Equal(new AuthorityStatus.Locked(), app.Authority.Status);
        held.Release();

        await locking.WaitAsync(_wait, Token);
        Assert.Equal(AuditDecision.Granted, (await asking.WaitAsync(_wait, Token)).Decision);
        await session.LockFinished.WaitAsync(_wait, Token);
        using (var file = ClaimedVault.Open(app.Fixture.Path_, TempVault.Password))
        {
            Assert.True(Served.Holds(file, kind), "the file does not hold the change");
        }

        Assert.Equal([("granted", "prompt")], app.Lines(kind));
    }

    /// <summary>A change of an agent or a terminal the lock's ten seconds did not cover is refused in plain words, and the log says it was not made.</summary>
    [Theory]
    [InlineData("agent", "making")]
    [InlineData("agent", "writing")]
    [InlineData("terminal", "making")]
    [InlineData("terminal", "writing")]
    [InlineData("agent", "waiting")]
    [InlineData("terminal", "waiting")]
    public async Task A_change_asked_over_a_connection_that_is_not_saved_in_time_is_refused_plainly(string kind, string at)
    {
        await using var app = await Served.StartAsync();
        var session = app.Authority.Session;
        var before = await File.ReadAllBytesAsync(app.Fixture.Path_, Token);
        using var held = Held.At(session.Unlocked!, at);
        var asking = app.AskAsync(kind);
        held.WaitUntilReached();

        var locking = session.LockAsync(VaultLockReason.Requested);
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open while the change was being saved");
        app.Clock.Advance(_limit);
        await session.KeyDropped.WaitAsync(_wait, Token);
        held.Release();
        await locking.WaitAsync(_wait, Token);

        var (decision, method, reason) = await asking.WaitAsync(_wait, Token);
        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked), (decision, method));
        Assert.Contains("the vault was locked before this was saved, so nothing changed; unlock it in keypaste, then try again", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("object", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllBytesAsync(app.Fixture.Path_, Token));
        Assert.Equal([("granted", "prompt"), ("denied", "vault-locked")], app.Lines(kind));
    }

    /// <summary>A person's lock closes every vault at once, though one of them still finishes an agent's save.</summary>
    [Fact]
    public async Task Every_vault_closes_at_once_while_one_still_saves()
    {
        await using var app = await Served.StartAsync(vaults: 2);
        var saving = app.Vaults!.InView.Session;
        var other = app.Vaults.All[1].Session;
        List<AppVaultSession> said = [];
        app.Vaults.Locked += (sender, _) => said.Add((AppVaultSession)sender!);
        using var held = Held.At(saving.Unlocked!, "writing");
        var asking = app.AskAsync("agent");
        held.WaitUntilReached();

        var locking = app.Vaults.LockAllAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => said.Count == 2, _wait, "the window was not told that both vaults locked");
        Assert.Equal((false, false), (saving.IsUnlocked, other.IsUnlocked));
        Assert.False(asking.IsCompleted);
        held.Release();

        await locking.WaitAsync(_wait, Token);
        Assert.Equal(AuditDecision.Granted, (await asking.WaitAsync(_wait, Token)).Decision);
    }

    /// <summary>Quitting closes every vault at once and ends only when the change being saved has reached the file.</summary>
    [Fact]
    public async Task Quitting_closes_every_vault_at_once_and_waits_for_the_change_being_saved()
    {
        await using var app = await Served.StartAsync(vaults: 2);
        var saving = app.Vaults!.All[1].Session;
        var path = saving.VaultPath!;
        using var held = Held.At(saving.Unlocked!, "writing");
        var change = saving.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        held.WaitUntilReached();
        var queued = saving.WriteAsync(vault => vault.AddTag(_example, "second"), added => added);
        var inView = app.Vaults.InView.Session;

        var quitting = app.Vaults.QuitAsync();
        await Eventually.HoldsAsync(() => !saving.IsUnlocked && !inView.IsUnlocked, _wait, "a vault stayed open while the change was being saved");
        await Task.Delay(300, Token);
        Assert.False(quitting.IsCompleted, "keypaste quit before the change was saved");
        held.Release();

        await quitting.WaitAsync(_wait, Token);
        Assert.Equal((WriteOutcome.Saved, WriteOutcome.Locked), ((await change).Outcome, (await queued).Outcome));
        using var file = ClaimedVault.Open(path, TempVault.Password);
        Assert.Equal(["changed"], file.Tags(_example));
    }

    /// <summary>A save the hardware key has already answered finishes; one still waiting for its touch is refused as locked, and nothing is asked after the lock.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_save_the_hardware_key_answered_finishes_and_one_waiting_for_a_touch_is_refused(bool answered)
    {
        using var fixture = new TempVault();
        var path = Path.Combine(fixture.Home, "touched.kdbx");
        using var device = new TouchedKey(new SoftwareYubiKey(RandomSecret()));

        using (var attached = new HardwareKey(device, 2))
        using (var created = ClaimedVault.CreateWith(path, TempVault.Password, null, attached))
        {
            created.AddEntry(new VaultEntry { Title = "example", Password = "x" });
            created.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, hardwareKeys: device);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value, null, 2));
        }

        using var held = answered ? Held.At(session.Unlocked!, "making") : null;
        device.Holds = !answered;
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);

        if (answered)
        {
            held!.WaitUntilReached();
        }
        else
        {
            Assert.True(device.Waiting.Wait(_wait, Token), "the key was never asked");
        }

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        var asked = device.Asked;
        held?.Release();
        var write = await saving.WaitAsync(_wait, Token);
        await session.KeyDropped.WaitAsync(_wait, Token);

        Assert.Equal(answered ? WriteOutcome.Saved : WriteOutcome.Locked, write.Outcome);
        Assert.Equal(asked, device.Asked);
    }

    /// <summary>The lock a change of what unlocks the vault asks for ends only the unlock it was made in: an unlock with the new password meanwhile stays open.</summary>
    [Fact]
    public async Task An_unlock_with_the_new_password_while_that_change_is_saved_stays_open()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var held = Held.At(session.Unlocked!, "writing");
        var changing = Task.Run(
            () =>
            {
                using var current = TempVault.Secret(TempVault.Password);
                using var next = TempVault.Secret(_newPassword);
                return session.ChangeAccess(current.Value, new VaultAccessChange(SetPassword: true, AccessKeyfileChange.Keep), next.Value, next.Value);
            },
            Token);
        held.WaitUntilReached();
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);

        var unlocking = Task.Run(() => Unlock(session, fixture, _newPassword), Token);
        await Task.Delay(300, Token);
        Assert.False(unlocking.IsCompleted, "the unlock did not wait for the change");
        held.Release();

        Assert.Equal(AccessChangeOutcome.ChangedAndLocked, (await changing.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(UnlockOutcome.Opened, await unlocking.WaitAsync(_wait, Token));
        Assert.True(session.IsUnlocked, "the change's own lock ended the new unlock");
    }

    /// <summary>The lock a refused reload asks for ends only the unlock it was asked in, as an access change's does.</summary>
    [Fact]
    public async Task An_unlock_with_the_new_password_while_a_reload_is_refused_stays_open()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        Assert.True(session.CountUse(_example));
        using var held = Held.At(session.Unlocked!, "making");
        var reloading = Task.Run(session.Reload, Token);
        held.WaitUntilReached();
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);

        using (var theirs = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            Assert.Equal(VaultAccessOutcome.Changed, theirs.ChangeAccess(new VaultAccessChange(SetPassword: true, AccessKeyfileChange.Keep), _newPassword, _newPassword).Outcome);
        }

        var unlocking = Task.Run(() => Unlock(session, fixture, _newPassword), Token);
        await Task.Delay(300, Token);
        Assert.False(unlocking.IsCompleted, "the unlock did not wait for the reload");
        held.Release();

        Assert.Equal(ReloadOutcome.Locked, (await reloading.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(UnlockOutcome.Opened, await unlocking.WaitAsync(_wait, Token));
        Assert.True(session.IsUnlocked, "the reload's own lock ended the new unlock");
    }

    /// <summary>A hardware key being added is asked nothing once the vault has locked, whether its touch was not asked for yet or is waited for.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_hardware_key_being_added_is_asked_nothing_after_the_lock(bool waiting)
    {
        using var fixture = new TempVault();
        using var device = new TouchedKey(new SoftwareYubiKey(RandomSecret())) { Holds = waiting };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, hardwareKeys: device);
        Assert.Equal(UnlockOutcome.Opened, Unlock(session, fixture));
        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        using var looked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);

        if (!waiting)
        {
            device.Finding = () =>
            {
                looked.Set();
                release.Wait(_wait);
            };
        }

        var changing = Task.Run(
            () =>
            {
                using var current = TempVault.Secret(TempVault.Password);
                var change = new VaultAccessChange(SetPassword: false, AccessKeyfileChange.Keep) { HardwareKeyChange = AccessHardwareKeyChange.Attach, HardwareKey = session.NewHardwareKey(2) };
                return session.ChangeAccess(current.Value, change, [], []);
            },
            Token);
        Assert.True((waiting ? device.Waiting : looked).Wait(_wait, Token), "the change never reached the key");
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        release.Set();

        Assert.Equal(AccessChangeOutcome.Locked, (await changing.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(waiting ? 1 : 0, device.Asked);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path_, Token));
        Assert.Single(lost);
        await session.KeyDropped.WaitAsync(_wait, Token);
    }

    /// <summary>A merge of a sync tool's conflicted copy is a save like any other: a lock waits for it, and at the limit closes its copies, so it writes nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_conflicted_copys_merge_finishes_at_the_lock_or_writes_nothing_after_the_limit(bool inTime)
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = Opened(fixture, clock);
        var copy = Path.Combine(fixture.Home, "vault (conflicted copy).kdbx");
        File.Copy(fixture.Path_, copy);

        using (var theirs = ClaimedVault.Open(copy, TempVault.Password))
        {
            theirs.AddEntry(new VaultEntry { Title = "theirs", Password = "x" });
            theirs.Save();
        }

        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);
        using var recommendations = new RecommendationsViewModel(session, fixture.Home);
        using var held = Held.At(session.Unlocked!, "writing");
        var merging = recommendations.MergeAsync(new ConflictedCopyRow(recommendations, copy));
        held.WaitUntilReached();

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        Assert.False(session.LockFinished.IsCompleted, "the lock finished before the merge did");
        Assert.False(session.KeyDropped.IsCompleted);

        if (!inTime)
        {
            clock.Advance(_limit);
            await session.KeyDropped.WaitAsync(_wait, Token);
        }

        held.Release();
        await merging.WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);
        await session.KeyDropped.WaitAsync(_wait, Token);

        if (inTime)
        {
            using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
            Assert.NotNull(file.Find(new EntryName(string.Empty, "theirs")));
        }
        else
        {
            Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path_, Token));
        }

        Assert.Equal(!inTime, File.Exists(copy));
        Assert.Equal(inTime ? 0 : 1, lost.Count);
    }

    /// <summary>A reload that saves what opening the file converted finishes that save at the lock, or closes its copy at the limit and writes nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reloads_save_finishes_at_the_lock_or_writes_nothing_after_the_limit(bool inTime)
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = Opened(fixture, clock);
        ForeignEdit.InFile(fixture.Path_, TempVault.Password, database =>
            database.RootGroup.GetEntries(true).First().Strings.Set("Region", new KeePassLib.Security.ProtectedString(false, "eu-west-1")));
        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        Vault? saved = null;
        session.Unlocked!.AddBeforeEachSave(vault =>
        {
            saved = vault;
            return false;
        });
        using var held = Held.At(session.Unlocked!, "writing");
        var reloading = Task.Run(session.Reload, Token);
        held.WaitUntilReached();

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        Assert.False(session.KeyDropped.IsCompleted);

        if (!inTime)
        {
            clock.Advance(_limit);
            await session.KeyDropped.WaitAsync(_wait, Token);
            Assert.True(saved!.IsClosed, "the reloaded copy kept the key past the limit");
        }

        held.Release();
        Assert.Equal(ReloadOutcome.Locked, (await reloading.WaitAsync(_wait, Token)).Outcome);
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.True(saved!.IsClosed);
        Assert.Equal(!inTime, Convert.ToHexString(before) == Convert.ToHexString(await File.ReadAllBytesAsync(fixture.Path_, Token)));
    }

    /// <summary>A merge asked for while another change is being saved waits its turn, and a lock refuses it.</summary>
    [Fact]
    public async Task A_conflicted_copys_merge_waits_its_turn_and_a_lock_refuses_it()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        var copy = Path.Combine(fixture.Home, "vault (conflicted copy).kdbx");
        File.Copy(fixture.Path_, copy);
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);
        using var recommendations = new RecommendationsViewModel(session, fixture.Home);
        using var held = Held.At(session.Unlocked!, "writing");
        var saving = session.WriteWholeAsync((vault, save) =>
        {
            vault.AddTag(_example, "changed");
            save(vault);
            return true;
        });
        held.WaitUntilReached();
        var merging = recommendations.MergeAsync(new ConflictedCopyRow(recommendations, copy));

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        held.Release();
        await merging.WaitAsync(_wait, Token);

        Assert.Equal(WriteOutcome.Saved, (await saving.WaitAsync(_wait, Token)).Outcome);
        Assert.True(File.Exists(copy), "the merge went on after the lock");
        Assert.Single(lost);
    }

    /// <summary>A share link's record is saved as any other change is: the lock waits for it, past the second it gives reads.</summary>
    [Theory]
    [InlineData("making")]
    [InlineData("writing")]
    public async Task A_share_links_save_finishes_after_the_lock(string at)
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = Opened(fixture, clock);
        using var server = new FakeShareServer { Now = clock.GetUtcNow() };
        using var shell = Sharing(session, fixture, clock, server);
        var sheet = shell.Share!;
        using var held = Held.At(session.Unlocked!, at);
        var sharing = Task.Run(() => sheet.CreateCommand.ExecuteAsync(null), Token);
        held.WaitUntilReached();

        var locking = session.LockAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open while the link was being saved");
        await locking.WaitAsync(_wait, Token);
        clock.Advance(VaultReads.FinishWithin);
        Assert.False(session.LockFinished.IsCompleted, "the lock did not wait for the link's save");
        held.Release();

        await sharing.WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);
        Assert.Null(sheet.Link);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.Equal(Assert.Single(server.Shares).Key, Assert.Single(new ShareStore(file).List()).Id);
    }

    /// <summary>With one vault open nothing can hold up the change being saved: a share link waits for it, and the lock refuses the link.</summary>
    [Fact]
    public async Task A_share_link_made_meanwhile_never_costs_the_change_being_saved()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = Opened(fixture, clock);
        using var server = new FakeShareServer { Now = clock.GetUtcNow() };
        using var shell = Sharing(session, fixture, clock, server);
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);
        var vault = session.Unlocked!;

        // Asked for before the change, since a link is not made from a vault that holds unsaved changes.
        var answered = new TaskCompletionSource();
        server.Held = answered.Task;
        var sharing = shell.Share!.CreateCommand.ExecuteAsync(null);
        using var held = Held.At(vault, "making");
        var saving = Change(session, "tag");
        held.WaitUntilReached();
        vault.AfterSerializing = null;
        using var linkSaves = Held.At(vault, "writing", only: () => !held.IsThisThread);

        // The answer's continuation, the link's save, runs on the thread that gives it.
        var sharer = new Thread(answered.SetResult) { IsBackground = true };
        sharer.Start();
        var waits = 0;
        await Eventually.HoldsAsync(
            () => (waits = server.Shares.Count == 1 && (sharer.ThreadState & ThreadState.WaitSleepJoin) != 0 ? waits + 1 : 0) > 5,
            _wait,
            "the link neither saved nor waited for its turn");

        var locking = session.LockAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open while the change was being saved");
        held.Release();
        Assert.Equal(WriteOutcome.Saved, await saving.WaitAsync(_wait, Token));
        linkSaves.Release();

        await locking.WaitAsync(_wait, Token);
        await sharing.WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);
        Assert.Equal("shared links", Assert.Single(lost).Item);
        Assert.Empty(server.Shares);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.True(Holds(file, "tag"), "the file does not hold the change");
        Assert.Empty(new ShareStore(file).List());
    }

    /// <summary>The window with its share sheet open on the example item.</summary>
    private static ShellViewModel Sharing(AppVaultSession session, TempVault fixture, ManualClock clock, FakeShareServer server)
    {
        TestAccount.SignIn(fixture.Home);
        var shell = new ShellViewModel(session, fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: clock) { ShareTransport = server };
        shell.OpenShare(_example);
        return shell;
    }

    private const string _newPassword = "another long master password";

    private static byte[] RandomSecret() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(20);

    private static void AnotherProgramSaves(TempVault fixture)
    {
        using var theirs = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        theirs.AddEntry(new VaultEntry { Title = "theirs", Password = "x" });
        theirs.Save();
    }

    private static bool Holds(Vault file, string kind) => kind switch
    {
        "move" => file.Find(new EntryName("moved", "example")) is not null,
        "tag" => file.Tags(_example)!.Contains("changed"),
        "variable" => file.Fields(_example)!.Any(field => field.Name == "DATABASE_URL"),
        _ => file.Find(new EntryName(string.Empty, "imported")) is not null,
    };

    private static async Task<WriteOutcome> Change(AppVaultSession session, string kind) => kind switch
    {
        "move" => (await session.WriteAsync(vault => vault.MoveEntry(_example, "moved", out EntryName? _), moved => moved == OrganizeOutcome.Moved)).Outcome,
        "tag" => (await session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added)).Outcome,
        "variable" => (await session.WriteAsync(vault => vault.SetFields(_example, [new FieldWrite("DATABASE_URL", "x")]), added => added)).Outcome,
        _ => (await session.WritingAsync(() => session.WriteWhole((vault, save) =>
        {
            vault.AddEntry(new VaultEntry { Title = "imported", Password = "x" });
            save(vault);
            return true;
        }))).Outcome,
    };

    private static AppVaultSession Opened(TempVault fixture, ManualClock clock)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Assert.Equal(UnlockOutcome.Opened, Unlock(session, fixture));
        return session;
    }

    private static UnlockOutcome Unlock(AppVaultSession session, TempVault fixture, string password = TempVault.Password)
    {
        using var master = TempVault.Secret(password);
        return session.TryUnlock(fixture.Path_, master.Value);
    }

    /// <summary>Holds a vault's next save once its bytes are made, while it waits for another save to end, or while it writes them.</summary>
    internal sealed class Held : IDisposable
    {
        private readonly ManualResetEventSlim _reached = new();
        private readonly ManualResetEventSlim _release = new();
        private int _thread;

        /// <summary>Whether the save it holds runs on this thread.</summary>
        internal bool IsThisThread => Volatile.Read(ref _thread) == Environment.CurrentManagedThreadId;

        /// <summary>Holds the vault's saves there, or only those <paramref name="only"/> picks when asked on a save's own thread.</summary>
        internal static Held At(Vault vault, string at, Exception? then = null, Func<bool>? only = null)
        {
            var held = new Held();

            if (at == "making")
            {
                vault.AfterSerializing = bytes =>
                {
                    held.Hold(then);
                    return bytes;
                };
            }
            else if (at == "waiting")
            {
                held.HoldTheGate();
            }
            else
            {
                vault.WhileWriting = _ =>
                {
                    if (only is null || only())
                    {
                        held.Hold(then);
                    }
                };
            }

            return held;
        }

        /// <summary>Takes the turn every save in the process waits for, until <see cref="Release"/>.</summary>
        private void HoldTheGate()
        {
            using var taken = new ManualResetEventSlim();
            var holding = new Thread(() => KeePassInterop.WhileNoSaveReplaces(() =>
            {
                SaveClock.WaitingForGate += OnWaiting;
                taken.Set();
                _release.Wait(_wait);
                SaveClock.WaitingForGate -= OnWaiting;
                return true;
            }))
            { IsBackground = true };
            holding.Start();
            Assert.True(taken.Wait(_wait, Token), "the gate was never free");
        }

        private void OnWaiting(long holder)
        {
            if (holder == KeePassInterop.HeldByAFileOperation)
            {
                _reached.Set();
            }
        }

        internal void WaitUntilReached() => Assert.True(_reached.Wait(_wait, Token), "the save never started");

        internal void Release() => _release.Set();

        public void Dispose() => _release.Set();

        private void Hold(Exception? then)
        {
            Volatile.Write(ref _thread, Environment.CurrentManagedThreadId);
            _reached.Set();
            _release.Wait(_wait);

            if (then is not null)
            {
                throw then;
            }
        }
    }

    /// <summary>A hardware key whose touch a test holds back until its wait is cancelled.</summary>
    private sealed class TouchedKey(SoftwareYubiKey inner) : IChallengeResponseDevice, IDisposable
    {
        private int _asked;

        internal bool Holds { get; set; }

        internal ManualResetEventSlim Waiting { get; } = new();

        internal int Asked => Volatile.Read(ref _asked);

        /// <summary>Runs as the key is looked for, before anything is asked of it.</summary>
        internal Action? Finding { get; set; }

        public IReadOnlyList<HardwareKeyInfo> Find()
        {
            Finding?.Invoke();
            return inner.Find();
        }

        public byte[] Respond(int slot, byte[] challenge, Action touchNeeded, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);

            if (Holds)
            {
                Waiting.Set();
                cancellationToken.WaitHandle.WaitOne(_wait);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return inner.Respond(slot, challenge, touchNeeded, cancellationToken);
        }

        public void Dispose() => Waiting.Dispose();
    }

    /// <summary>A vault, or two, open in the app and served to a connection, for a person who allows everything.</summary>
    private sealed class Served : IAsyncDisposable
    {
        private readonly AppAuthority? _alone;

        private Served(TempVault fixture, ManualClock clock, AppAuthority? alone, OpenVaults? vaults)
        {
            Fixture = fixture;
            Clock = clock;
            _alone = alone;
            Vaults = vaults;
        }

        internal TempVault Fixture { get; }

        internal ManualClock Clock { get; }

        internal OpenVaults? Vaults { get; }

        internal AppAuthority Authority => _alone ?? Vaults!.InView.Authority;

        private ApproverClient Client { get; set; } = null!;

        private string Session { get; set; } = string.Empty;

        internal static async Task<Served> StartAsync(int vaults = 1)
        {
            var fixture = new TempVault();
            fixture.Sees();
            var clock = new ManualClock(AppClock.Start);
            AppVaultSession NewSession() => new(CheapKeyDerivation.Policy, clock, home: fixture.Home);
#pragma warning disable CA2000 // The authority owns the session, and the open vaults own both, as at launch.
            var served = vaults == 1
                ? new Served(fixture, clock, new AppAuthority(NewSession(), null, () => new Allows()), null)
                : new Served(fixture, clock, null, new OpenVaults(NewSession(), NewSession, (_, session) => new AppAuthority(session, null, () => new Allows())));
#pragma warning restore CA2000
            Assert.Equal(UnlockOutcome.Opened, Unlock(served.Authority.Session, fixture));

            if (served.Vaults is { } open)
            {
                var path = Path.Combine(fixture.Home, "other.kdbx");
                File.Copy(fixture.Path_, path);
                using var master = TempVault.Secret(TempVault.Password);
                Assert.Equal(UnlockOutcome.Opened, open.Add().Session.TryUnlock(path, master.Value));
            }

            served.Client = await served.ConnectAsync();
            return served;
        }

        internal async Task<ApproverClient> ConnectAsync()
        {
            var serving = Assert.IsType<AuthorityStatus.Serving>(Authority.Status);
            var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _wait, Token);
            Assert.NotNull(client);
            var attached = await client.AttachAsync(new AttachRequest(Fixture.Path_), Token);
            Session = attached!.Session!;
            return client;
        }

        internal async Task<(AuditDecision? Decision, AuditMethod? Method, string Reason)> AskAsync(string kind)
        {
            if (kind == "agent")
            {
                var saved = await Client.SaveAsync(
                    new SaveRequest { Item = "example", Field = "API_TOKEN", Reason = "new token", Exposure = ["**"], ClientLabel = TempVault.Agent, Vault = Fixture.Path_, Session = Session },
                    Token);
                return (saved?.Decision, saved?.Method, saved?.Reason ?? string.Empty);
            }

            var edited = await Client.EditAsync(new EditRequest(new SetPassword(_example, NewSecret.Of("from-the-terminal"))) { Vault = Fixture.Path_, Session = Session }, Token);
            return (edited?.Decision, edited?.Method, edited?.Reason ?? string.Empty);
        }

        /// <summary>The password an agent asks for, or null when it is refused or nothing answers.</summary>
        internal async Task<string?> TryReadAsync(ApproverClient client)
        {
            try
            {
                var reply = await client.RequestAsync(
                    new CredentialRequest { Entry = "example", Field = "password", Reason = "deploy", Exposure = ["**"], ClientName = "claude-code", ClientLabel = TempVault.Agent, Vault = Fixture.Path_, Session = Session },
                    Token);
                return reply?.Value;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return null;
            }
        }

        internal static bool Holds(Vault file, string kind) => kind == "agent"
            ? file.Fields(_example)!.Any(field => field.Name == "API_TOKEN")
            : file.Find(_example)!.Password == "from-the-terminal";

        /// <summary>The decision and method of each line about the change, in order.</summary>
        internal List<(string Decision, string Method)> Lines(string kind)
        {
            using var stream = new FileStream(Core.Home.KeypasteHome.AuditPath(Fixture.Home), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            List<(string, string)> lines = [];

            while (reader.ReadLine() is { } line)
            {
                using var record = JsonDocument.Parse(line);

                if (record.RootElement.TryGetProperty("tool", out var tool) && tool.GetString()!.Contains(kind == "agent" ? "save" : "edit", StringComparison.Ordinal))
                {
                    lines.Add((record.RootElement.GetProperty("decision").GetString()!, record.RootElement.GetProperty("method").GetString()!));
                }
            }

            return lines;
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            Vaults?.Dispose();
            _alone?.Dispose();
            Fixture.Dispose();
        }
    }

    private sealed class Allows : IApprovalChannel
    {
        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);

        public ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(new SaveAnswer(ApprovalAnswer.ApprovedOnce, "agent-value"));
    }
}
