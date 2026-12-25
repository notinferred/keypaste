using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Windows.Tests;

/// <summary>
/// The app's Windows build reaches Windows Hello only on Windows, and on a hosted runner, where nobody has set Windows
/// Hello up, reports it unavailable, so a password unlock keeps nothing and the screen offers only the full unlock.
/// </summary>
/// <remarks>
/// A machine with Windows Hello set up needs a person: making the key, the prompt's focus, cancelling, the PIN and a
/// YubiKey vault resumed are checked by hand.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class WindowsHelloTests : IDisposable
{
    private const string _master = "correct-horse-battery-staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-windows-hello-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_Windows_build_reaches_Windows_Hello_only_on_Windows()
    {
        var keys = MachineQuickUnlock.Keys(_directory);

        // The Windows Hello type exists only in the Windows target, so the test knows it by its name.
        Assert.Equal(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041), keys?.Name == "Windows Hello");
    }

    [Fact]
    public async Task On_a_hosted_runner_Windows_Hello_is_unavailable_and_the_screen_offers_only_the_full_unlock()
    {
        Assert.SkipUnless(
            OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Only a hosted Windows runner is known to have no Windows Hello set up.");

        var signer = MachineQuickUnlock.Keys(_directory);
        Assert.NotNull(signer);
        Assert.False(signer.IsAvailable());

        var path = Path.Combine(_directory, "vault.kdbx");
        using (var created = ClaimedVault.Create(path, _master))
        {
            created.Save();
        }

        RecentVaults.Save(KeypasteHome.RecentPath(_directory), [new RecentVault(path, new DateTimeOffset(2026, 7, 26, 14, 3, 11, TimeSpan.Zero))]);
        Assert.True(AppSettings.Save(KeypasteHome.SettingsPath(_directory), AppSettings.Default.WithQuickUnlock(VaultIdentity.Of(_directory, path), on: true)));
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(), home: _directory, quickUnlock: signer);
        var landed = 0;

        using (var unlock = new UnlockViewModel(session, _directory, new NoPicker(), () => landed++))
        {
            foreach (var c in _master)
            {
                unlock.Type(c);
            }

            await unlock.UnlockAsync();
        }

        Assert.Equal(1, landed);
        Assert.Equal(QuickUnlockOutcome.Unavailable, session.TurnOnQuickUnlock());
        session.Lock(VaultLockReason.Manual);

        Assert.False(session.CanResume(path));
        using var locked = new UnlockViewModel(session, _directory, new NoPicker(), () => landed++, lockedBy: VaultLockReason.Manual);
        Assert.False(locked.OffersQuickUnlock);
        Assert.True(locked.UnlockIsPrimary);
        Assert.False(locked.LeadsWithQuickUnlock);
    }

    /// <summary>A picker nobody answers; these tests choose no file.</summary>
    private sealed class NoPicker : IVaultFilePicker
    {
        public Task<string?> PickExistingAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickNewAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickExportDestinationAsync(string suggestedName) => Task.FromResult<string?>(null);

        public Task<string?> PickKeyfileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickDotEnvAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
    }
}
