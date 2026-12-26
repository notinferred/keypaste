using Keypaste.Core;
using Keypaste.Desktop.Tests.Session;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>The unlocked screens let go of their vault completely, so the test that made its folder can delete it.</summary>
[Trait("Level", "Integration")]
public sealed class UnlockedScreensTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Closing_waits_for_a_save_that_outlasts_the_apps_own_limit()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new TempVault();
        using var context = new UnlockedScreens(fixture.Path_, TempVault.Password, home: fixture.Home);
        var session = context.Session;

        // Held before the save takes the turn every save in the process waits for, so tests beside this one go on.
        using var held = LockDuringASaveTests.Held.At(context.Vault, "making");
        var saving = session.WriteAsync(vault => vault.AddTag(new EntryName(string.Empty, "example"), "changed"), added => added);
        held.WaitUntilReached();

        var closing = Task.Factory.StartNew(context.Dispose, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await Task.WhenAny(closing, Task.Delay(session.LockSaveWait + TimeSpan.FromSeconds(2), token));
        Assert.False(session.LockFinished.IsCompleted);
        Assert.False(closing.IsCompleted, "the screens closed while the vault's lock file was still open");

        held.Release();
        await closing.WaitAsync(_wait, token);
        await saving.WaitAsync(_wait, token);
        Assert.True(session.LockFinished.IsCompleted);
    }
}
