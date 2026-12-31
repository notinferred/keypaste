using Keypaste.Core;
using Keypaste.Core.Tests;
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
