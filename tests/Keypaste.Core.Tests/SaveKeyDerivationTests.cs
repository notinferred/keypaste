using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Tests.HardwareKeys;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A save derives its key once, before it takes the vault's lock, and its read-back opens the bytes with that key; an edit
/// on another thread waits only for the bytes to be made, and one made after them stays unsaved (D.6).
/// </summary>
[Trait("Level", "Integration")]
[Trait("Needs", "CultureFree")]
public sealed class SaveKeyDerivationTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(20);

    private static readonly byte[] _keySecret = Convert.FromHexString("00112233445566778899aabbccddeeff00112233");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-save-kdf-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_save_at_the_production_cost_derives_its_key_once_and_its_file_opens()
    {
        var path = Path.Combine(_directory, "once.kdbx");

        using (var vault = ClaimedVault.Create(path, _master, KeyDerivationPolicy.Production))
        {
            vault.Save();
            vault.AddEntry(new VaultEntry { Title = "Mail", Password = "p" });

            var timing = SaveTimings.Of(vault.Save);

            Assert.True(timing.Succeeded, SaveTimings.Describe(timing));
            Assert.Equal(1, timing.Derivations);
        }

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Contains(reopened.ReadEntries(), entry => entry.Title == "Mail");
    }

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
        var timing = SaveTimings.Of(vault.Save);

        Assert.Equal(1, timing.Derivations);
        Assert.Equal(asked + 1, device.Challenges.Count);
    }

    [Fact]
    public async Task An_edit_during_the_key_derivation_does_not_wait_for_it_and_is_saved()
    {
        var path = Path.Combine(_directory, "edit-during-derivation.kdbx");
        var cancel = TestContext.Current.CancellationToken;
        using HeldYubiKey device = new(new SoftwareYubiKey(_keySecret));
        using HardwareKey key = new(device, 2);

        using (var vault = ClaimedVault.CreateWith(path, _master, null, key))
        {
            vault.Save();
            device.Hold();
            var save = Task.Run(vault.Save, cancel);

            Assert.True(device.Asked.Wait(_patience, cancel), "the save never asked the hardware key for its new seed");
            var edit = Task.Run(() => vault.AddEntry(new VaultEntry { Title = "Added while deriving", Password = "p" }), cancel);
            var editFinished = await Task.WhenAny(edit, Task.Delay(_patience, cancel)) == edit;
            device.Release();
            await save.WaitAsync(_patience, cancel);

            Assert.True(editFinished, "the edit waited for the save's key derivation, so the vault's lock was held through it");
            Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        }

        using HardwareKey again = new(new SoftwareYubiKey(_keySecret), 2);
        using var reopened = ClaimedVault.Open(path, _master, null, again);
        Assert.Contains(reopened.ReadEntries(), entry => entry.Title == "Added while deriving");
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
