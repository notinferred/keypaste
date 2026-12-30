using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.FakeBrowser;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Keypaste.Model;
using Xunit;

namespace Keypaste.Browser.Tests;

/// <summary>
/// A relay in this process with the fake browser on its standard input and output, over anonymous pipes as a browser starts
/// it, and a fake owner of its vault on a real pipe.
/// </summary>
internal sealed class RelayRig : IAsyncDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-relay-tests-").FullName;
    private readonly AnonymousPipeServerStream _toRelay = new(PipeDirection.Out);
    private readonly AnonymousPipeClientStream _relayInput;
    private readonly AnonymousPipeServerStream _fromRelay = new(PipeDirection.In);
    private readonly AnonymousPipeClientStream _relayOutput;
    private readonly CancellationTokenSource _stop = new();

    /// <param name="owner">Whether the first vault's owner starts answering.</param>
    /// <param name="others">The names of the vaults after the first, each with a fake owner of its own that starts answering.</param>
    internal RelayRig(bool owner = true, params string[] others)
        : this(null, owner, others)
    {
    }

    /// <param name="app">The desktop app installed beside the relay, which the person's click may start with keypaste closed; or null for none.</param>
    /// <param name="owner">Whether the first vault's owner starts answering.</param>
    /// <param name="others">The names of the vaults after the first, each with a fake owner of its own that starts answering.</param>
    internal RelayRig(IAppStarter? app, bool owner, params string[] others)
    {
        _relayInput = new AnonymousPipeClientStream(PipeDirection.In, _toRelay.ClientSafePipeHandle);
        _relayOutput = new AnonymousPipeClientStream(PipeDirection.Out, _fromRelay.ClientSafePipeHandle);

        List<RelayVault> vaults = [.. new[] { "vault" }.Concat(others).Select(Vault)];
        Vaults = vaults;
        Options = new RelayOptions(BrowserIdentity.ChromeWebStore, () => HasVaults ? vaults : [])
        {
            ClosedApp = app is null ? null : new ClosedApp(app, _home, StartClock),
            PassForeground = pipe => Steps.Enqueue(pipe.IsConnected ? "passed" : "passed unconnected"),
        };
        Owner = new FakeOwner(vaults[0].PipeName);

        if (owner)
        {
            Owner.Listen();
        }

        foreach (var (name, vault) in others.Zip(vaults.Skip(1)))
        {
            var other = new FakeOwner(vault.PipeName);
            other.Listen();
            Others[name] = other;
        }

        Browser = new ExtensionClient(_toRelay, _fromRelay);
        Running = Relay.RunAsync(Options, _relayInput, _relayOutput, Error, _stop.Token);
    }

    internal RelayOptions Options { get; }

    /// <summary>Whether the relay finds the rig's vaults; false is a computer where no vault was made yet.</summary>
    internal bool HasVaults { get; set; } = true;

    /// <summary>The vaults the relay finds, the first the one it asks first.</summary>
    internal IReadOnlyList<RelayVault> Vaults { get; }

    /// <summary>The first vault, which the relay asks first.</summary>
    internal string VaultPath => Vaults[0].Path;

    /// <summary>Where the app open and locked on the first vault listens.</summary>
    internal string LockedAppName => Vaults[0].LockedAppName;

    /// <summary>Where the app open and locked on the first vault listens for a browser's request to unlock.</summary>
    internal string UnlockName => Vaults[0].UnlockName;

    /// <summary>The first vault as every keypaste process names it, which a locked app's endpoints hold requests for.</summary>
    internal VaultIdentity Identity => VaultIdentity.Of(_home, VaultPath);

    /// <summary>The rig's keypaste home, whose pairings file a locked app's unlock reads.</summary>
    internal string Home => _home;

    /// <summary>The first vault's owner.</summary>
    internal FakeOwner Owner { get; }

    /// <summary>The owners of the vaults after the first, by name.</summary>
    internal Dictionary<string, FakeOwner> Others { get; } = new(StringComparer.Ordinal);

    internal ExtensionClient Browser { get; }

    /// <summary>The relay, until it returns its exit code.</summary>
    internal Task<int> Running { get; }

    /// <summary>The clock starts of a closed app are limited and waited on.</summary>
    internal StillClock StartClock { get; } = new();

    /// <summary>Each time the relay let the app come in front, <c>passed</c>, with what a test adds, in order.</summary>
    internal ConcurrentQueue<string> Steps { get; } = new();

    /// <summary>What the relay wrote to standard error.</summary>
    internal StringWriter Error { get; } = new();

    /// <summary>The browser's end of the relay's standard input, for bytes a test writes as they are.</summary>
    internal Stream ToRelay => _toRelay;

    /// <summary>The browser's end of the relay's standard output.</summary>
    internal Stream FromRelay => _fromRelay;

    /// <summary>A relay that has exchanged keys, the browser holding the host's key.</summary>
    internal static Task<RelayRig> KeyedAsync(bool owner = true, params string[] others) => KeyedAsync(null, owner, others);

    /// <summary>A relay that has exchanged keys, beside the desktop app <paramref name="app"/> stands in for.</summary>
    internal static async Task<RelayRig> KeyedAsync(IAppStarter? app, bool owner, params string[] others)
    {
        var rig = new RelayRig(app, owner, others);
        var reply = await rig.Browser.ChangePublicKeysAsync(TestContext.Current.CancellationToken);
        Assert.Equal("true", (string?)reply["success"]);
        return rig;
    }

    /// <summary>Closes the relay's standard input, as a browser does to end its host.</summary>
    internal void CloseInput() => _toRelay.Dispose();

    /// <summary>Closes the relay's end of its standard output, once it has stopped, so the browser reads to the end of what it wrote.</summary>
    internal void CloseOutput() => _relayOutput.Dispose();

    /// <summary>A vault in the rig's home, by name, with a pipe of its own.</summary>
    private RelayVault Vault(string name)
    {
        var path = Path.Combine(_home, name + ".kdbx");
        var identity = VaultIdentity.Of(_home, path);
        return new RelayVault(path, "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), LockedAppEndpoint.NameFor(identity), BrowserUnlockEndpoint.NameFor(identity));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _toRelay.Dispose();
        _relayInput.Dispose();
        _fromRelay.Dispose();
        _relayOutput.Dispose();

        try
        {
            await Running.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or TimeoutException)
        {
            // Pulling the pipes away is how a test that left the relay running ends it.
        }

        Browser.Dispose();
        await Owner.DisposeAsync();

        foreach (var other in Others.Values)
        {
            await other.DisposeAsync();
        }

        _stop.Dispose();
        Error.Dispose();
        Directory.Delete(_home, recursive: true);
    }
}

/// <summary>A clock whose time never passes, so no limit on it runs out however slow the test, while its timers still end; it counts them, each a wait.</summary>
internal sealed class StillClock : TimeProvider
{
    private readonly DateTimeOffset _now = System.GetUtcNow();
    private int _waits;

    internal int Waits => Volatile.Read(ref _waits);

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Interlocked.Increment(ref _waits);
        return System.CreateTimer(callback, state, dueTime, period);
    }
}

/// <summary>
/// The vault's owner as the relay meets it: attaches a browser to its session, or says it is locked, and answers a browser's
/// four requests as a test sets them, keeping each request it read. Any other request ends the connection unanswered.
/// </summary>
internal sealed class FakeOwner(string pipeName) : IApproverHandler, IAsyncDisposable
{
    private ApproverListener? _listener;
    private CancellationTokenSource? _stop;
    private Task? _running;

    /// <summary>The session a browser attaches to, or null to answer every attach as locked.</summary>
    internal string? Session { get; set; } = "session-one";

    /// <summary>The database hash an attachment is told, or null for an owner that pairs no browsers.</summary>
    internal string? DatabaseHash { get; set; }

    /// <summary>What an attachment is told this owner decides beyond 1.0.0, or null for an owner older than that.</summary>
    internal IReadOnlyList<string>? Features { get; set; }

    /// <summary>Every request this owner read, in order.</summary>
    internal ConcurrentQueue<object> Heard { get; } = new();

    /// <summary>The requests other than attaching.</summary>
    internal IReadOnlyList<object> Asked => [.. Heard.Where(request => request is not AttachRequest)];

    internal BrowserReply PairReply { get; set; } = new(BrowserOutcome.Done, string.Empty) { Pairing = "keypaste on this computer" };

    internal BrowserReply CheckReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserListReply ListReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserFillReply FillReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserReply ShowReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserReply LockReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserGenerateReply GenerateReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserSaveReply SaveReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserCodeReply CodeReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserHasCodeReply HasCodeReply { get; set; } = new(BrowserOutcome.Done, string.Empty);

    internal BrowserNeverSitesReply NeverSitesReply { get; set; } = new(BrowserOutcome.Done, string.Empty) { Fingerprint = "0123456789abcdef" };

    /// <summary>Starts answering on the pipe, as an owner does once it unlocks.</summary>
    internal void Listen()
    {
        _stop = new CancellationTokenSource();
        _listener = new ApproverListener(pipeName, this, PipeCaller.Identify);
        _running = _listener.RunAsync(_stop.Token);
    }

    /// <summary>Stops answering and ends every connection, as an owner's lock does.</summary>
    internal async Task StopAsync()
    {
        if (_stop is null || _running is null || _listener is null)
        {
            return;
        }

        await _stop.CancelAsync();

        try
        {
            await _running;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Tearing the listener down is how it stops.
        }

        _listener.Dispose();
        _stop.Dispose();
        (_listener, _stop, _running) = (null, null, null);
    }

    public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken)
    {
        Heard.Enqueue(request);

        return ValueTask.FromResult(Session is { } session
            ? AttachReply.To(session) with { DatabaseHash = DatabaseHash, BrowserFeatures = Features }
            : AttachReply.Refused(AuditMethod.VaultLocked, "the vault is locked"));
    }

    public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken) =>
        Unasked<NamesReply>(request);

    public ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken) =>
        Unasked<CredentialReply>(request);

    public ValueTask<LockReply> LockAsync(LockRequest request, string connectionId, CancellationToken cancellationToken) =>
        Unasked<LockReply>(request);

    public ValueTask<BrowserReply> PairBrowserAsync(BrowserPairRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, PairReply);

    public ValueTask<BrowserReply> CheckBrowserAsync(BrowserCheckRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, CheckReply);

    public ValueTask<BrowserListReply> ListBrowserAsync(BrowserListRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, ListReply);

    public ValueTask<BrowserFillReply> ReleaseBrowserAsync(BrowserReleaseRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, FillReply with { Release = FillReply.Release ?? new OpenRelease() });

    public ValueTask<BrowserReply> ShowBrowserAsync(BrowserShowRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, ShowReply);

    public ValueTask<BrowserReply> LockBrowserAsync(BrowserLockRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, LockReply);

    public ValueTask<BrowserGenerateReply> GenerateBrowserAsync(BrowserGenerateRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, GenerateReply with { Release = GenerateReply.Release ?? new OpenRelease() });

    public ValueTask<BrowserSaveReply> SaveBrowserAsync(BrowserSaveRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, SaveReply);

    public ValueTask<BrowserCodeReply> CodeBrowserAsync(BrowserCodeRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, CodeReply with { Release = CodeReply.Release ?? new OpenRelease() });

    public ValueTask<BrowserHasCodeReply> HasCodeBrowserAsync(BrowserHasCodeRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, HasCodeReply);

    public ValueTask<BrowserNeverSitesReply> NeverSitesBrowserAsync(BrowserNeverSitesRequest request, string connectionId, CancellationToken cancellationToken) =>
        Answer(request, NeverSitesReply);

    public void Disconnected(string connectionId)
    {
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private ValueTask<T> Answer<T>(object request, T reply)
    {
        Heard.Enqueue(request);
        return ValueTask.FromResult(reply);
    }

    // Throwing ends the connection unanswered.
    private ValueTask<T> Unasked<T>(object request)
    {
        Heard.Enqueue(request);
        throw new InvalidOperationException($"the relay sent the owner {request.GetType().Name}");
    }
}
