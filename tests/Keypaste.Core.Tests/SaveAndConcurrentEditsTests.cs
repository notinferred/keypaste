using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Tests.HardwareKeys;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A save makes its bytes outside the vault's lock and keeps them only if no edit landed meanwhile, so an edit on another thread
/// neither waits for a key derivation or a hardware key's touch nor goes missing; and its read-back derives the key again on its own,
/// so a hardware key, which keeps its answer for the same challenge, is still asked once (D.6).
/// </summary>
[Trait("Level", "Integration")]
[Trait("Needs", "CultureFree")]
public sealed class SaveAndConcurrentEditsTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(20);

    private static readonly byte[] _keySecret = Convert.FromHexString("00112233445566778899aabbccddeeff00112233");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-save-lock-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_save_under_a_hardware_key_asks_the_key_once()
    {
        var path = Path.Combine(_directory, "key.kdbx");
        SoftwareYubiKey device = new(_keySecret);
        using HardwareKey key = new(device, 2);
        using var vault = ClaimedVault.CreateWith(path, _master, null, key);
        vault.Save();
        var asked = device.Challenges.Count;

        vault.AddEntry(new VaultEntry { Title = "Mail", Password = "p" });
        vault.Save();

        Assert.Equal(asked + 1, device.Challenges.Count);
    }

    [Fact]
    public async Task An_edit_made_while_the_bytes_are_made_does_not_wait_and_has_them_made_again()
    {
        var path = Path.Combine(_directory, "edit-during-bytes.kdbx");
        var cancel = TestContext.Current.CancellationToken;
        using HeldYubiKey device = new(new SoftwareYubiKey(_keySecret));
        using HardwareKey key = new(device, 2);

        using (var vault = ClaimedVault.CreateWith(path, _master, null, key))
        {
            vault.Save();
            device.Hold();
            var save = Task.Run(vault.Save, cancel);

            Assert.True(device.Asked.Wait(_patience, cancel), "the save never asked the hardware key for its new seed");
            var edit = Task.Run(() => vault.AddEntry(new VaultEntry { Title = "Added while saving", Password = "p" }), cancel);
            var editFinished = await Task.WhenAny(edit, Task.Delay(_patience, cancel)) == edit;
            device.Release();
            await save.WaitAsync(_patience, cancel);

            Assert.True(editFinished, "the edit waited for the hardware key's touch, so the vault's lock was held through it");
            Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        }

        using HardwareKey again = new(new SoftwareYubiKey(_keySecret), 2);
        using var reopened = ClaimedVault.Open(path, _master, null, again);
        Assert.Contains(reopened.ReadEntries(), entry => entry.Title == "Added while saving");
    }

    [Fact]
    public void An_edit_made_while_the_bytes_are_written_stays_unsaved()
    {
        var path = Path.Combine(_directory, "edit-during-write.kdbx");

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.Save();
            vault.AddEntry(new VaultEntry { Title = "Before", Password = "p" });
            var edited = false;
            vault.WhileWriting = _ =>
            {
                if (!edited)
                {
                    edited = true;
                    using var added = new ManualResetEventSlim();
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        vault.AddEntry(new VaultEntry { Title = "After", Password = "p" });
                        added.Set();
                    });
                    Assert.True(added.Wait(_patience), "an edit waited for the file write, so the vault's lock was held through it");
                }
            };

            vault.Save();
            vault.WhileWriting = null;

            Assert.Equal(VaultSaveStatus.Unsaved, vault.SaveState().Status);
        }

        using var reopened = ClaimedVault.Open(path, _master);
        var titles = reopened.ReadEntries().Select(entry => entry.Title).ToList();
        Assert.Contains("Before", titles);
        Assert.DoesNotContain("After", titles);
    }

    /// <summary>With a hardware key attached, a save makes its bytes again under the lock after one edit landed, so a person is asked for two touches at most (D.6).</summary>
    [Fact]
    public async Task With_a_hardware_key_a_save_asks_two_touches_at_most_however_many_edits_land()
    {
        var path = Path.Combine(_directory, "two-touches.kdbx");
        var cancel = TestContext.Current.CancellationToken;
        using SteppedYubiKey device = new(new SoftwareYubiKey(_keySecret));
        using HardwareKey key = new(device, 2);
        using var vault = ClaimedVault.CreateWith(path, _master, null, key);
        vault.Save();
        device.Step = true;
        var save = Task.Run(vault.Save, cancel);

        Assert.True(device.Asked.Wait(_patience, cancel), "the save never asked for its first touch");
        await Task.Run(() => vault.AddEntry(new VaultEntry { Title = "First", Password = "p" }), cancel).WaitAsync(_patience, cancel);
        device.Proceed.Release();

        Assert.True(device.Asked.Wait(_patience, cancel), "the save never asked again after the edit");
        var second = Task.Run(() => vault.AddEntry(new VaultEntry { Title = "Second", Password = "p" }), cancel);
        device.Proceed.Release();
        await save.WaitAsync(_patience, cancel);
        await second.WaitAsync(_patience, cancel);

        Assert.Equal(2, device.Touches);
        Assert.Equal(VaultSaveStatus.Unsaved, vault.SaveState().Status);
    }

    /// <summary>A hardware key that, while stepped, signals each ask and answers only when let go, one ask at a time.</summary>
    private sealed class SteppedYubiKey(SoftwareYubiKey inner) : IChallengeResponseDevice, IDisposable
    {
        private int _touches;

        internal bool Step { get; set; }

        internal SemaphoreSlim Asked { get; } = new(0);

        internal SemaphoreSlim Proceed { get; } = new(0);

        internal int Touches => Volatile.Read(ref _touches);

        public IReadOnlyList<HardwareKeyInfo> Find() => inner.Find();

        public byte[] Respond(int slot, byte[] challenge, Action touchNeeded, CancellationToken cancellationToken)
        {
            if (Step)
            {
                Interlocked.Increment(ref _touches);
                Asked.Release();
                Proceed.Wait(_patience, cancellationToken);
            }

            return inner.Respond(slot, challenge, touchNeeded, cancellationToken);
        }

        public void Dispose()
        {
            Proceed.Release(8);
            Asked.Dispose();
            Proceed.Dispose();
        }
    }

    /// <summary>A hardware key that, once held, waits before answering until released, so a test can act while a save derives.</summary>
    private sealed class HeldYubiKey(SoftwareYubiKey inner) : IChallengeResponseDevice, IDisposable
    {
        private readonly ManualResetEventSlim _released = new(initialState: true);

        internal ManualResetEventSlim Asked { get; } = new();

        internal void Hold() => _released.Reset();

        public void Dispose()
        {
            Release();
            _released.Dispose();
            Asked.Dispose();
        }

        internal void Release() => _released.Set();

        public IReadOnlyList<HardwareKeyInfo> Find() => inner.Find();

        public byte[] Respond(int slot, byte[] challenge, Action touchNeeded, CancellationToken cancellationToken)
        {
            if (!_released.IsSet)
            {
                Asked.Set();
                _released.Wait(_patience, cancellationToken);
            }

            return inner.Respond(slot, challenge, touchNeeded, cancellationToken);
        }
    }
}
