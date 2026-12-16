using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// What a drawn window's test waits for before it reads Saved: the writes of sessions still in use, never a write a disposed session left
/// running, which would otherwise hold every later test in the process.
/// </summary>
[Trait("Level", "Integration")]
public sealed class WritingVaultsTests : IDisposable
{
    private readonly TempVault _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_write_counts_while_its_session_is_in_use_and_not_once_the_session_is_disposed()
    {
        using var held = new ManualResetEventSlim();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_fixture.Path_, master.Value));

        var writing = session.WritingAsync(() => held.Wait(TimeSpan.FromSeconds(30)));
        Eventually.Holds(() => AppVaultSession.WritingVaults.Contains(_fixture.Path_), TimeSpan.FromSeconds(10), "the write never counted");

        var disposing = Task.Run(session.Dispose, TestContext.Current.CancellationToken);
        Eventually.Holds(() => !AppVaultSession.WritingVaults.Contains(_fixture.Path_), TimeSpan.FromSeconds(10), "a disposed session's write still counted");

        held.Set();
        await writing;
        await disposing;
    }
}
