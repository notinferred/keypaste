using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The app keeps a project folder's <c>.env</c> up to date by itself: at an unlock, a save and a look every few seconds, and never while locked.</summary>
[Trait("Level", "Integration")]
public sealed class EnvFileKeeperTests : IDisposable
{
    private static readonly TimeSpan _within = TimeSpan.FromSeconds(30);

    private readonly TempVault _fixture = new();
    private readonly TempHome _folder = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;
    private readonly EnvFileKeeper _keeper;

    public EnvFileKeeperTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "PORT", "8080");
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
        _keeper = new EnvFileKeeper(_session);
        Unlock();
    }

    private string EnvPath => Path.Combine(_folder.Path, ".env");

    public void Dispose()
    {
        _keeper.Dispose();
        _session.Dispose();
        _folder.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task A_saved_change_reaches_the_file_and_one_made_while_locked_does_at_the_unlock()
    {
        TurnOn();
        Assert.Contains("PORT=8080\n", await File.ReadAllTextAsync(EnvPath, Token), StringComparison.Ordinal);

        var saved = _session.Write(
            vault =>
            {
                ProjectVariables.Set(vault, "acme-api", "PORT", "9090");
                return true;
            },
            changed => changed);
        Assert.Equal(WriteOutcome.Saved, saved.Outcome);
        await _keeper.Working.WaitAsync(_within, Token);
        Assert.Contains("PORT=9090\n", await File.ReadAllTextAsync(EnvPath, Token), StringComparison.Ordinal);

        _session.Lock(VaultLockReason.Manual);
        await _session.LockFinished.WaitAsync(_within, Token);
        Assert.Null(_keeper.Files);

        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "PORT", "7070");
            vault.Save();
        }

        _clock.Advance(EnvFileKeeper.Poll);
        await _keeper.Working.WaitAsync(_within, Token);
        Assert.Contains("PORT=9090\n", await File.ReadAllTextAsync(EnvPath, Token), StringComparison.Ordinal);

        Unlock();
        await _keeper.Working.WaitAsync(_within, Token);
        Assert.Contains("PORT=7070\n", await File.ReadAllTextAsync(EnvPath, Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_by_hand_is_seen_at_the_next_look()
    {
        TurnOn();
        await _keeper.Working.WaitAsync(_within, Token);
        await File.WriteAllTextAsync(EnvPath, "PORT=mine-now\n", Token);

        _clock.Advance(EnvFileKeeper.Poll);
        await _keeper.Working.WaitAsync(_within, Token);

        Assert.Equal(KeptEnvStatus.ChangedByHand, Assert.Single(_keeper.Files!.States).Status);
        Assert.Equal("PORT=mine-now\n", await File.ReadAllTextAsync(EnvPath, Token));
    }

    [Fact]
    public async Task An_error_nobody_foresaw_still_tells_the_screens_how_each_file_stands()
    {
        TurnOn();
        await _keeper.Working.WaitAsync(_within, Token);
        var told = 0;
        _keeper.Changed += (_, _) => told++;

        // No path holds a NUL, so asking the system about this one throws what nothing expects.
        _session.Write(
            vault =>
            {
                var home = AgentRulesFile.For(_fixture.Home, _session.Identity!).HomeId()!;
                var kept = KeptEnvChoices.Read(vault, home);
                return KeptEnvChoices.Write(vault, home, [.. kept, kept[0] with { Folder = "made\0up" }]);
            },
            changed => changed);

        await Assert.ThrowsAsync<ArgumentException>(() => _keeper.Working.WaitAsync(_within, Token));
        Assert.Equal(1, told);
        Assert.Equal([KeptEnvStatus.UpToDate, KeptEnvStatus.CannotWrite], _keeper.Files!.States.Select(state => state.Status));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private void Unlock()
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    private void TurnOn()
    {
        var files = _keeper.Files!;
        var result = files.TurnOn(files.Preview(_folder.Path, ".env", "acme-api", "dev"));
        Assert.True(result.Done, result.Reason);
    }
}
