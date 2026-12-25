using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste lock</c> against a real owner on a real pipe: it reports a lock once the owner answers that
/// the session has ended, and asks for no password.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LockVerbTests : IDisposable
{
    private readonly CliHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private int Lock() => _harness.Run("lock", "--vault", _harness.VaultPath);

    /// <summary>Both shapes an owner locks in: the agent stops listening, the desktop keeps listening and refuses.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lock_EndsTheOwnersLifetime_AndConfirms(bool stopsListening)
    {
        await using var owner = SessionOwner.Start(
            _harness,
            stopsListening ? SessionOwner.LockKind.StopsListening : SessionOwner.LockKind.KeepsListening);

        _harness.AssertExit(ExitCode.Success, Lock());

        Assert.False(owner.Lifetime.IsLive);
        Assert.Equal($"  ✓ locked {_harness.VaultPath} · agents paused" + Environment.NewLine, _harness.Err);
        Assert.Empty(_harness.Out);
        Assert.Empty(_harness.Prompt.PromptsSeen);

        if (stopsListening)
        {
            await owner.Stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void Lock_NothingUnlocked_ExitsZero()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

        _harness.AssertExit(ExitCode.Success, Lock());

        Assert.Equal($"  nothing to lock: no keypaste app using {KeypasteHome.EnvironmentVariable}={_harness.Environment[KeypasteHome.EnvironmentVariable]} has {_harness.VaultPath} unlocked" + Environment.NewLine, _harness.Err);
        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    /// <summary>An app of another home, such as one opened from the Dock while the terminal has KEYPASTE_HOME set, may have the vault open, so each command speaks for its own home alone.</summary>
    [Fact]
    public async Task With_the_vault_open_in_an_app_of_another_home_each_command_says_which_home_it_means()
    {
        var home = _harness.Environment[KeypasteHome.EnvironmentVariable]!;
        var other = Directory.CreateDirectory(Path.Combine(home, "another-home")).FullName;
        await using var owner = SessionOwner.Start(_harness, SessionOwner.LockKind.KeepsListening, pipe: ApproverEndpoint.Prefix + VaultIdentity.Of(home, _harness.VaultPath).Key);
        _harness.Environment.Remove(ApproverEndpoint.EnvironmentVariable);
        _harness.Environment[KeypasteHome.EnvironmentVariable] = other;

        _harness.AssertExit(ExitCode.Success, Lock());
        Assert.Equal($"  nothing to lock: no keypaste app using KEYPASTE_HOME={other} has {_harness.VaultPath} unlocked" + Environment.NewLine, _harness.Err);

        _harness.Run("doctor", "--vault", _harness.VaultPath);
        Assert.Contains($"no keypaste app using KEYPASTE_HOME={other} has the vault open; agents that use it are refused", _harness.Out, StringComparison.Ordinal);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "--run", "on", "--vault", _harness.VaultPath));
        Assert.Contains($"no keypaste app using KEYPASTE_HOME={other} has the vault unlocked, and only the app can seal", _harness.Err, StringComparison.Ordinal);
        Assert.True(owner.Lifetime.IsLive);

        _harness.Environment[KeypasteHome.EnvironmentVariable] = home;
        _harness.AssertExit(ExitCode.Success, Lock());
        Assert.False(owner.Lifetime.IsLive);
    }

    /// <summary>The app locked on the vault answers whether an unlock was waiting for Touch ID or Windows Hello, which the command then says it locked.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Lock_AsksTheLockedApp_WhetherAnUnlockWasWaiting(bool waiting)
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var vault = VaultIdentity.Of(KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]), _harness.VaultPath);
        using var app = LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(vault), vault, new WaitingToUnlock(TimeProvider.System), _ => { }, _ => { }, TimeProvider.System, () => waiting);

        _harness.AssertExit(ExitCode.Success, Lock());

        var said = waiting ? $"  ✓ locked {_harness.VaultPath} · agents paused" : $"  nothing to lock: no keypaste app using {KeypasteHome.EnvironmentVariable}={_harness.Environment[KeypasteHome.EnvironmentVariable]} has {_harness.VaultPath} unlocked";
        Assert.Equal(said + Environment.NewLine, _harness.Err);
    }

    /// <summary>An app that took the request and hung up may still have an unlock waiting, so the command doesn't say there was nothing to lock.</summary>
    [Fact]
    public async Task Lock_WhenTheLockedAppTakesTheRequestAndSaysNothing_Fails()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var name = LockedAppEndpoint.NameFor(VaultIdentity.Of(KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]), _harness.VaultPath));
        await using var app = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var hungUp = HangUpAsync(app);

        _harness.AssertExit(ExitCode.InternalError, Lock());

        await hungUp;
        Assert.Contains("keypaste lock: the keypaste app did not answer", _harness.Err, StringComparison.Ordinal);

        static async Task HangUpAsync(NamedPipeServerStream app)
        {
            await app.WaitForConnectionAsync(TestContext.Current.CancellationToken);
            using var reader = new StreamReader(app, leaveOpen: true);
            await reader.ReadLineAsync(TestContext.Current.CancellationToken);
            app.Disconnect();
        }
    }

    /// <summary>A socket a crashed app left behind is no app, so there is nothing to lock.</summary>
    [Fact]
    public void Lock_WithOnlyACrashedAppsSocket_SaysThereWasNothingToLock()
    {
        var approver = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = approver;
        using var left = new LeftSocket(approver);

        _harness.AssertExit(ExitCode.Success, Lock());

        Assert.True(left.IsThere, "no socket was left behind");
        Assert.Contains("nothing to lock", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>An app that is there and turns this command away may have the vault open, so the command says it failed and what to do.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Lock_TurnedAwayByTheApp_FailsAndSaysTheVaultMayBeOpen(bool unlocked)
    {
        var approver = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = approver;
        var locked = LockedAppEndpoint.NameFor(VaultIdentity.Of(KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]), _harness.VaultPath));
        using var app = new RefusingPipe(unlocked ? approver : locked);

        _harness.AssertExit(ExitCode.InternalError, Lock());

        Assert.Equal("keypaste lock: can't reach the keypaste app, so the vault may still be open; lock it in the app" + Environment.NewLine, _harness.Err);
        Assert.Empty(_harness.Out);
        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    /// <summary>An app that has the vault and isn't listening where the command looks may have it open, so its claim on the vault decides.</summary>
    [Fact]
    public void Lock_WithTheVaultHeldByAnAppThatIsNotListening_FailsAndSaysTheVaultMayBeOpen()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        using var held = Claimed(OwnerKind.DesktopApp);

        AssertMayBeOpen();
        Assert.True(held.IsHeld);
    }

    /// <summary>A listener whose queue is full refuses as a socket a crash left does, so only the claim tells the two apart.</summary>
    [Fact]
    public void Lock_WithTheVaultHeldByAnAppWhoseQueueIsFull_FailsAndSaysTheVaultMayBeOpen()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only macOS refuses a connection to a full queue");
        var approver = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = approver;
        var endpoint = new UnixDomainSocketEndPoint(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + approver));
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(endpoint);
        listener.Listen(1);
        var waiting = new List<Socket>();

        try
        {
            Assert.Throws<SocketException>(() =>
            {
                while (waiting.Count < 1000)
                {
                    waiting.Add(new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified));
                    waiting[^1].Connect(endpoint);
                }
            });

            using var held = Claimed(OwnerKind.DesktopApp);
            AssertMayBeOpen();
        }
        finally
        {
            waiting.ForEach(socket => socket.Dispose());
        }
    }

    /// <summary>A crashed app leaves its name beside a claim the system let go of, so there is nothing to lock.</summary>
    [Fact]
    public void Lock_WithOnlyACrashedAppsName_SaysThereWasNothingToLock()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var held = Claimed(OwnerKind.DesktopApp);
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        var name = Path.Combine(home, VaultClaim.DirectoryName, held.Vault.Key + ".owner");
        var left = File.ReadAllText(name);
        held.Dispose();
        File.WriteAllText(name, left);

        _harness.AssertExit(ExitCode.Success, Lock());

        Assert.Equal(OwnerKind.DesktopApp, VaultClaim.HolderOf(home, _harness.VaultPath)?.Kind);
        Assert.Contains("nothing to lock", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>Another keypaste command holds the claim while it writes, and has nothing <c>keypaste lock</c> could lock.</summary>
    [Fact]
    public void Lock_WithTheVaultHeldByAnotherCommand_SaysThereWasNothingToLock()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        using var held = Claimed(OwnerKind.CommandLine);

        _harness.AssertExit(ExitCode.Success, Lock());

        Assert.Contains("nothing to lock", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>An app that has just locked gives the claim back before the command looks, or a moment after, and either way the vault is locked.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public async Task Lock_WhenTheAppLetsGoOfTheVaultMeanwhile_SaysThereWasNothingToLock(int afterItsAnswer)
    {
        var pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = pipe;
        var held = Claimed(OwnerKind.DesktopApp);
        var app = LockedOwnerAsync();

        _harness.AssertExit(ExitCode.Success, Lock());

        await app;
        Assert.Contains("nothing to lock", _harness.Err, StringComparison.Ordinal);

        async Task LockedOwnerAsync()
        {
            var token = TestContext.Current.CancellationToken;
            using var _ = held;
            await using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await server.WaitForConnectionAsync(token);
            using var framer = new MessageFramer(server, ownsStream: false);
            Assert.True(ApproverProtocol.TryDecode(await framer.ReadAsync(token), out AttachRequest? _));

            if (afterItsAnswer == 0)
            {
                held.Dispose();
            }

            await framer.WriteAsync(ApproverProtocol.Encode(AttachReply.Refused(AuditMethod.VaultLocked, "the vault is locked")), token);
            await Task.Delay(afterItsAnswer, token);
        }
    }

    /// <summary>An app that answers as locked and never gives the claim back was reached, so the command says what it still has rather than that it can't reach it.</summary>
    [Fact]
    public void Lock_WhenTheLockedAppAnswersAndKeepsTheVault_FailsAndSaysTheAppStillHasIt()
    {
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        using var held = Claimed(OwnerKind.DesktopApp);
        using var app = LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(held.Vault), held.Vault, new WaitingToUnlock(TimeProvider.System), _ => { }, _ => { }, TimeProvider.System, () => false);

        _harness.AssertExit(ExitCode.InternalError, Lock());

        Assert.Equal("keypaste lock: the keypaste app still has this vault, so it may still be open; check it in the app" + Environment.NewLine, _harness.Err);
    }

    private VaultClaim Claimed(OwnerKind kind)
    {
        Assert.True(VaultClaim.TryAcquire(KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]), _harness.VaultPath, kind, out var claim, out var refusal), refusal);
        return claim;
    }

    private void AssertMayBeOpen()
    {
        _harness.AssertExit(ExitCode.InternalError, Lock());

        Assert.Equal("keypaste lock: can't reach the keypaste app, so the vault may still be open; lock it in the app" + Environment.NewLine, _harness.Err);
        Assert.Empty(_harness.Out);
        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    /// <summary>
    /// The owner's reply is the confirmation, so an owner whose connection neither answers nor ends after
    /// it replies, as an owner's closing one did on Windows for three seconds, is
    /// reported locked at once and asked nothing more.
    /// </summary>
    [Fact]
    public async Task Lock_TakesTheOwnersReply_AndAsksNothingMoreOnItsConnection()
    {
        var pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = pipe;
        using var done = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var owner = LingeringOwnerAsync(pipe, done.Token);

        var exit = Lock();
        await done.CancelAsync();

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal($"  ✓ locked {_harness.VaultPath} · agents paused" + Environment.NewLine, _harness.Err);
        Assert.Equal(0, await owner);
    }

    [Fact]
    public async Task Lock_OwnerWithoutLockNow_IsRefused_Exit2()
    {
        await using var owner = SessionOwner.Start(_harness);

        _harness.AssertExit(ExitCode.InternalError, Lock());

        Assert.Contains("keypaste lock: the keypaste app with this vault open cannot be locked from outside", _harness.Err, StringComparison.Ordinal);
        Assert.True(owner.Lifetime.IsLive);
    }

    /// <summary>Attaches the verb and answers its lock as a locked owner does, then holds the connection, answering nothing, until the test is done.</summary>
    /// <returns>How many frames arrived after the lock's reply.</returns>
    private static async Task<int> LingeringOwnerAsync(string pipe, CancellationToken done)
    {
        await using var server = new NamedPipeServerStream(
            pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync(done);
        using var framer = new MessageFramer(server, ownsStream: false);

        var attach = await framer.ReadAsync(done);
        Assert.True(ApproverProtocol.TryDecode(attach, out AttachRequest? _));
        await framer.WriteAsync(ApproverProtocol.Encode(AttachReply.To("lingering-session")), done);

        var lockNow = await framer.ReadAsync(done);
        Assert.True(ApproverProtocol.TryDecode(lockNow, out LockRequest? _));
        await framer.WriteAsync(ApproverProtocol.Encode(new LockReply(true, string.Empty)), done);

        var after = 0;

        try
        {
            while (await framer.ReadAsync(done) is not null)
            {
                after++;
            }
        }
        catch (OperationCanceledException)
        {
            // The test is done with the connection.
        }

        return after;
    }
}
