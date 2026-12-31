using Keypaste.Core;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;
using static Keypaste.Desktop.Tests.Session.LockDuringASaveTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A generated value leaves the window before the vault has saved it, so its keep waits for nothing the person does next: a closed window, another value, a form
/// saved over it, a lock or a quit.
/// </summary>
[Trait("Level", "Integration")]
public sealed class GeneratedValueKeptTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);
    private static readonly EntryName _example = new(string.Empty, "example");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>While another change is being saved the keep has not begun, and the lock makes it before the key goes; every other change waiting is still refused.</summary>
    [Theory]
    [InlineData(nameof(VaultLockReason.Manual))]
    [InlineData(nameof(VaultLockReason.Idle))]
    [InlineData(nameof(VaultLockReason.Shutdown))]
    public async Task A_lock_makes_a_keep_that_still_waits_its_turn(string reason)
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var held = Held.At(session.Unlocked!, "writing");
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        held.WaitUntilReached();
        using var countdown = Countdown();
        var value = Generated(countdown);
        var made = value.Compose();
        var keeping = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);
        var again = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);
        var queued = session.WriteAsync(vault => vault.AddTag(_example, "second"), added => added);

        // The window clears its value as it closes.
        value.Dispose();
        var locking = session.LockAsync(Enum.Parse<VaultLockReason>(reason));
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open");
        Assert.False(keeping.IsCompleted);
        held.Release();

        Assert.Null(await keeping.WaitAsync(_wait, Token));
        Assert.Null(await again.WaitAsync(_wait, Token));
        Assert.Equal(WriteOutcome.Saved, (await saving.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(WriteOutcome.Locked, (await queued.WaitAsync(_wait, Token)).Outcome);
        await locking.WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Equal(["changed"], AssertHolds(fixture, made));
    }

    /// <summary>A lock right after, with nothing else being saved, finds the keep before, during or after its turn, and it is kept once either way.</summary>
    [Fact]
    public async Task A_lock_right_after_a_copy_loses_nothing()
    {
        for (var round = 0; round < 12; round++)
        {
            using var fixture = new TempVault();
            using var session = Opened(fixture, new ManualClock(AppClock.Start));
            using var countdown = Countdown();
            using var value = Generated(countdown);
            var keeping = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);

            if (round % 3 == 1)
            {
                await Task.Yield();
            }
            else if (round % 3 == 2)
            {
                await Task.Delay(round, Token);
            }

            await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
            Assert.Null(await keeping.WaitAsync(_wait, Token));
            await session.LockFinished.WaitAsync(_wait, Token);
            AssertHolds(fixture, value.Compose());
        }
    }

    /// <summary>The keep whose save is under way as the lock comes finishes, and is not made a second time.</summary>
    [Fact]
    public async Task A_lock_lets_a_keep_being_saved_finish_once()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var held = Held.At(session.Unlocked!, "writing");
        using var countdown = Countdown();
        using var value = Generated(countdown);
        var keeping = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);
        held.WaitUntilReached();
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        held.Release();

        Assert.Null(await keeping.WaitAsync(_wait, Token));
        await session.LockFinished.WaitAsync(_wait, Token);
        AssertHolds(fixture, value.Compose());
    }

    /// <summary>A lock keeps its key no longer than its limit, so a keep not saved by then is lost, and the notice after the next unlock says so.</summary>
    [Fact]
    public async Task A_keep_not_saved_within_the_locks_limit_is_named_after_the_unlock()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = Opened(fixture, clock);
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        using var held = Held.At(session.Unlocked!, "writing");
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added, DroppedEdit.Nothing);
        held.WaitUntilReached();
        using var countdown = Countdown();
        using var value = Generated(countdown);
        var keeping = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        clock.Advance(session.LockSaveWait);
        await session.KeyDropped.WaitAsync(_wait, Token);
        held.Release();

        Assert.Equal(WriteOutcome.Locked, (await saving.WaitAsync(_wait, Token)).Outcome);
        var failure = await keeping.WaitAsync(_wait, Token);
        Assert.Null(failure!.Unsaid);
        Assert.Equal("Generated password", Assert.Single(lost).Item);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path_, Token));
    }

    /// <summary>A value kept in one vault, whose turn never came before another vault took its place, is never written to that other one, and is said to be lost.</summary>
    [Fact]
    public async Task A_lock_never_writes_a_replaced_vaults_value_into_the_vault_that_replaced_it()
    {
        using var fixture = new TempVault();
        using var other = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        var first = session.Identity!.Key;
        using var release = new ManualResetEventSlim();
        var busy = session.WritingAsync(() => release.Wait(_wait));
        using var countdown = Countdown();
        using var value = Generated(countdown);
        var keeping = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(other.Path_, master.Value));
        }

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);
        release.Set();
        await busy.WaitAsync(_wait, Token);

        Assert.NotNull(await keeping.WaitAsync(_wait, Token));
        Assert.Equal(first, Assert.Single(lost).VaultKey);

        foreach (var path in (string[])[fixture.Path_, other.Path_])
        {
            using var file = ClaimedVault.Open(path, TempVault.Password);
            Assert.Empty(file.ReadGeneratorHistory());
        }
    }

    /// <summary>A lock asks a hardware key for no touch, so a value it would have needed one for is lost, and the notice says that is why.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_keep_that_needs_a_touch_is_lost_to_a_lock_which_says_so(bool begun)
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

        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        var before = await File.ReadAllBytesAsync(path, Token);
        device.Holds = true;
        using var release = new ManualResetEventSlim(begun);
        _ = session.WritingAsync(() => release.Wait(_wait));
        using var countdown = Countdown();
        using var value = Generated(countdown);
        var keeping = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);

        if (begun)
        {
            Assert.True(device.Waiting.Wait(_wait, Token), "the key was never asked");
        }

        var asked = device.Asked;
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        release.Set();

        Assert.NotNull(await keeping.WaitAsync(_wait, Token));
        Assert.Equal(asked, device.Asked);
        Assert.Equal("The generated password wasn’t kept in the generator history. The vault locked before your YubiKey was touched.", Said(Assert.Single(lost)));
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Token));
    }

    /// <summary>A lock merges nothing, so a value waiting as another program saves the file is lost, that program's save stays, and the notice says that is why.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_keep_overtaken_by_another_programs_save_is_lost_to_a_lock_which_says_so(bool begun)
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        using var release = new ManualResetEventSlim(begun);
        using var held = begun ? Held.At(session.Unlocked!, "making") : null;
        _ = session.WritingAsync(() => release.Wait(_wait));
        using var countdown = Countdown();
        using var value = Generated(countdown);
        var keeping = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);

        if (begun)
        {
            held!.WaitUntilReached();
            await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        }

        AnotherProgramSaves(fixture);
        var theirs = await File.ReadAllBytesAsync(fixture.Path_, Token);

        if (!begun)
        {
            await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        }

        release.Set();
        held?.Release();

        Assert.NotNull(await keeping.WaitAsync(_wait, Token));
        Assert.Equal("The generated password wasn’t kept in the generator history. Another program had changed the vault when it locked.", Said(Assert.Single(lost)));
        await session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Equal(theirs, await File.ReadAllBytesAsync(fixture.Path_, Token));
    }

    /// <summary>What a lock owes is made one by one, so one that throws leaves the others kept and nothing of its own.</summary>
    [Fact]
    public async Task A_write_that_throws_at_the_lock_loses_only_itself()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var release = new ManualResetEventSlim();
        _ = session.WritingAsync(() => release.Wait(_wait));
        using var countdown = Countdown();
        using var value = Generated(countdown);
        using var after = Generated(countdown);
        var first = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);
        var throws = session.WriteThroughLockAsync<bool>(
            vault =>
            {
                vault.AddTag(_example, "half");
                throw new VaultException("This one can't be made.");
            },
            made => made);
        var second = GeneratorHistoryViewModel.KeepAsync(session, after, itemUuid: null);

        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);
        await session.LockFinished.WaitAsync(_wait, Token);
        release.Set();

        Assert.Null(await first.WaitAsync(_wait, Token));
        Assert.Null(await second.WaitAsync(_wait, Token));
        Assert.Equal(WriteOutcome.Locked, (await throws.WaitAsync(_wait, Token)).Outcome);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.Equal(2, file.ReadGeneratorHistory().Count);
        Assert.DoesNotContain("half", file.Tags(_example) ?? []);
    }

    /// <summary>Between a vault's lock and its generator's window going, nothing leaves the window that nobody would keep.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_leaves_a_window_whose_vault_has_just_locked(bool copies)
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        using var field = new SecretField(countdown);
        using var generator = new GeneratorWindowViewModel(new Generators(), countdown, made => GeneratorHistoryViewModel.KeepAsync(session, made, null), new GeneratorUse(new GeneratorPlace("github", "Password"), GeneratorUse.Into(field)) { Target = field });
        await session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);

        await (copies ? generator.CopyCommand : generator.UseCommand).ExecuteAsync(null).WaitAsync(_wait, Token);

        Assert.Equal((0, false), (clipboard.SetCount, field.HasValue));
        Assert.Equal("The generated password wasn’t kept in the generator history. The vault locked first. It wasn’t copied or applied.", generator.Note);
    }

    [Fact]
    public async Task Quitting_waits_for_a_keep_that_still_waits_its_turn()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var held = Held.At(session.Unlocked!, "writing");
        _ = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        held.WaitUntilReached();
        using var countdown = Countdown();
        using var value = Generated(countdown);
        _ = GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null);

        var quitting = Task.Run(session.Dispose, Token);
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open");
        held.Release();
        await quitting.WaitAsync(_wait, Token);
        AssertHolds(fixture, value.Compose());
    }

    [Fact]
    public async Task A_keep_that_fails_says_why_and_leaves_nothing_in_the_vault()
    {
        using var fixture = new TempVault();
        using var session = Opened(fixture, new ManualClock(AppClock.Start));
        using var countdown = Countdown();
        using var value = Generated(countdown);

        using (var held = Held.At(session.Unlocked!, "making", new VaultException("There is not enough space on the disk.")))
        {
            held.Release();
            var failure = await GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null).WaitAsync(_wait, Token);
            Assert.Equal("The generated password wasn’t kept in the generator history. There is not enough space on the disk.", failure!.Problem);
            Assert.Equal("Generated password", failure.Unsaid!.Item);
            Assert.Empty(session.Unlocked!.ReadGeneratorHistory());
        }

        session.Unlocked!.AfterSerializing = null;
        Assert.Null(await GeneratorHistoryViewModel.KeepAsync(session, value, itemUuid: null).WaitAsync(_wait, Token));
        Assert.Single(session.Unlocked!.ReadGeneratorHistory());
    }

    /// <summary>A new item saved while its password's keep still waits links that one value to the item, as it does once the keep has ended.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_new_item_links_its_value_whether_or_not_the_keep_has_ended(bool ended) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generated-linked-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var form = NewItemForm.Open(entries, "New account");
        var vault = shell.Session.Unlocked!;
        using var release = new ManualResetEventSlim(ended);
        var busy = shell.Session.WritingAsync(() => release.Wait(_wait));
        form.OpenGeneratorCommand.Execute(null);
        var chosen = form.Generators.Shown!.Reveal()!;

        form.Generators.Shown.UseCommand.Execute(null);
        Assert.True(form.Password.Holds(chosen));
        Assert.Null(form.Generators.Shown);

        if (ended)
        {
            UntilSaved();
            Assert.Null(Assert.Single(vault.ReadGeneratorHistory()).ItemUuid);
        }

        entries.ConfirmAddCommand.Execute(null);
        release.Set();
        UntilSaved();

        Assert.True(busy.IsCompleted);
        var name = new EntryName(string.Empty, "New account");
        Assert.Equal(chosen, vault.Find(name)!.Password);
        var kept = Assert.Single(vault.ReadGeneratorHistory());
        Assert.Equal(vault.EntryUuid(name), kept.ItemUuid);

        void UntilSaved() => Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                return !shell.Session.IsWriting;
            },
            _wait,
            "the save did not end");
    });

    /// <summary>With the generator's window gone, the notice that waits for keypaste's own window says that a value wasn't kept.</summary>
    [Fact]
    public Task The_notice_says_a_value_was_not_kept_once_its_window_is_gone() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generated-not-kept-");
        using var held = Held.At(shell.Session.Unlocked!, "making", new VaultException("There is not enough space on the disk."));
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var generator = shell.Shell.Generators.Shown!;
        var made = generator.Reveal();
        generator.CopyCommand.Execute(null);
        Assert.Equal(made, shell.Clipboard.Content);
        generator.CancelCommand.Execute(null);
        Assert.Empty(shell.Shell.Toasts.Lost);
        held.Release();

        Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                return shell.Shell.Toasts.Lost.Count > 0;
            },
            _wait,
            "nothing said that the value wasn't kept");
        Assert.Equal("The generated password wasn’t kept in the generator history. There is not enough space on the disk.", shell.Shell.Toasts.Lost[0].Message);
    });

    private static string Said(DroppedEdit lost) => lost.Said!;

    /// <summary>The vault's file keeps that one value; gives back the example item's tags in it.</summary>
    private static IReadOnlyList<string>? AssertHolds(TempVault fixture, string value)
    {
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        using var kept = file.ReadGenerated(Assert.Single(file.ReadGeneratorHistory()).Id);
        Assert.True(kept!.Value.SequenceEqual(value));
        return file.Tags(_example);
    }

    private static ClipboardCountdown Countdown() => new(new FakeClipboard(), new ManualClock(AppClock.Start));

    private static SecretField Generated(ClipboardCountdown countdown)
    {
        var value = new SecretField(countdown);
        value.Generate(SecretRecipe.Default);
        return value;
    }

    private static AppVaultSession Opened(TempVault fixture, ManualClock clock)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        return session;
    }
}
