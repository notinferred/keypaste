using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// An agent can bring up the unlock screen, but only the person can enable password entry. A cancelled wait ends without release.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LockedAppTests
{
    private const string _lookupTitle = "STRIPE_KEY";
    private const string _nobody = "the keypaste app does not have the vault unlocked";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Credential => new()
    {
        ["ids"] = new[] { "env/dev/STRIPE_KEY#password" },
        ["reason"] = "deploy the billing service to staging",
    };

    private static Dictionary<string, object?> Run(McpHarness harness) => new()
    {
        ["command"] = new[] { Reporter.Path },
        ["directory"] = Path.GetDirectoryName(harness.VaultPath),
        ["project"] = "acme-api",
        ["reason"] = "run the pending migration",
    };

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static JsonElement Line(string text)
    {
        using var parsed = JsonDocument.Parse(text);
        return parsed.RootElement.Clone();
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;

    // An approver nobody runs, so every call finds nothing holding the vault, a listing included; in its own home, so a change for less has ceilings to lower.
    private static McpHarness WithNobodyHoldingTheVault(TimeProvider? clock = null) =>
        new("keypaste-unheld-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)))
        {
            InItsOwnHome = true,
            Clock = clock ?? TimeProvider.System,
        };

    // A request for a value, a run and a listing, in that order.
    private static async Task<List<CallToolResult>> AskEveryWayAsync(McpClient client, McpHarness harness)
    {
        List<CallToolResult> results = [];

        results.Add(await client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token));
        results.Add(await client.CallToolAsync(ToolText.RunToolName, Run(harness), cancellationToken: Token));
        results.Add(await client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token));

        return results;
    }

    /// <summary>How many rows the app on <paramref name="endpoint"/> held before one of the test's own, which it holds after every request that reached it first.</summary>
    private static async Task<int> RowsBeforeOursAsync(string endpoint, WaitingToUnlock waiting)
    {
        var (token, refusal) = await LockedAppEndpoint.WaitAsync(endpoint, UnlockWaitKind.Agent, "the test", "a marker", Token);
        Assert.True(token is not null, $"the test's own row was not held: {refusal}");
        var rows = waiting.Waiting;
        waiting.Refuse(token);
        return rows.TakeWhile(row => row.Token != token).Count();
    }

    // A vault of a harness serving several, in the process's own home as that harness names them.
    private static LockedAppEndpoint ListenFor(McpHarness harness, string vaultName, WaitingToUnlock waiting, TimeProvider clock)
    {
        var vault = VaultIdentity.Of(KeypasteHome.Resolve(null), Path.Combine(Path.GetDirectoryName(harness.VaultPath)!, vaultName + ".kdbx"));
        return LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(vault), vault, waiting, _ => { }, _ => { }, clock);
    }

    // Each endpoint runs on the real clock, so advancing a waiting list's ManualClock cannot cut a status check short at its line bound.
    private static LockedAppEndpoint Listen(string name, McpHarness harness, WaitingToUnlock waiting, TimeProvider clock) =>
        LockedAppEndpoint.Listen(name, VaultIdentity.Of(Path.GetDirectoryName(harness.AuditPath)!, harness.VaultPath), waiting, _ => { }, _ => { }, clock);

    [Theory]
    [InlineData("opened", true, null, null)]
    [InlineData("opening", true, null, null)]
    [InlineData("cancel", false, "cancelled", null)]
    [InlineData("refuse", false, "cancelled", null)]
    [InlineData("write-failed", false, null, "failed")]
    public async Task AnOwnerAlreadyListening_ReceivesOnlyTheStillWantedRequest(string transition, bool sent, string? appMethod, string? bridgeMethod)
    {
        await using var approver = new FakeApprover();
        var bridge = new ManualClock();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true, Clock = bridge };
        var client = await harness.StartAsync();
        using var log = new OwnerLog(Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app"));
        var waiting = new WaitingToUnlock(TimeProvider.System, () => transition == "write-failed" ? null : log.Log);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1 && bridge.PendingTimers >= 2, _wait, "the bridge never waited");
        var held = Assert.Single(waiting.Waiting);
        approver.StartApproving();
        if (transition == "opened")
        {
            waiting.Unlocked(harness.VaultPath);
        }
        else if (transition is "refuse" or "write-failed")
        {
            waiting.Refuse(held.Token);
        }

        app.Dispose();
        if (transition == "cancel")
        {
            await harness.EndInputAsync();
        }
        else
        {
            bridge.Advance(UnlockHold.Poll);
        }

        var result = await asking.WaitAsync(_wait, Token);
        waiting.Unlocked(harness.VaultPath);
        if (sent)
        {
            Assert.Single(approver.Received);
            Assert.False(result.IsError, TextOf(result));
        }
        else
        {
            Assert.Empty(approver.Received);
            Assert.True(result.IsError);
        }

        Assert.Equal(appMethod is null ? [] : new[] { appMethod }, log.Lines().Select(line => Text(line, "method")));
        Assert.Equal(bridgeMethod is null ? [] : new[] { bridgeMethod }, harness.AuditLines().Select(line => Text(Line(line), "method")));
        Assert.Empty(waiting.Waiting);
    }

    [Fact]
    public async Task WithTheAppLockedOnThisVault_EachRequestAndAListingWaits_AndOnceItsTimeRunsOutIsRefusedSayingToAskAgain_InOneLineTheAppWrote()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        var appLog = Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app-audit.jsonl");
        Assert.True(AuditLog.TryOpen(appLog, TimeProvider.System, out var log, out var error), error);
        using var opened = log;
        var waiting = new WaitingToUnlock(clock, () => log);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);

        var asking = AskEveryWayAsync(client, harness);

        // Each request in turn waits on the unlock screen until its 45 seconds run out on the app's clock.
        var rows = new List<UnlockWait>();

        for (var request = 0; request < 3; request++)
        {
            await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1, _wait, $"request {request} never waited on the unlock screen");
            rows.Add(waiting.Waiting[0]);
            Assert.False(asking.IsCompleted, $"the calls ended while request {request} waited");
            clock.Advance(WaitingToUnlock.Expiry);
        }

        var results = await asking.WaitAsync(_wait, Token);

        Assert.All(results, result => Assert.True(result.IsError));
        Assert.Equal([ToolText.AppLocked, ToolText.AppLocked, ToolText.AppLocked], results.Select(TextOf));
        Assert.Contains("Ask again", ToolText.AppLocked, StringComparison.Ordinal);
        // What a row says is capped as a title is, so a long program path is cut short.
        Assert.Equal(["a value", Model.EntryNameSanitizer.SanitizeAskedForPerson("run " + Reporter.Path, WaitingToUnlock.LongestAsked).Text, "item names"], rows.Select(row => row.Asked));
        Assert.All(rows, row => Assert.Equal((UnlockWaitKind.Agent, McpHarness.ClientLabel), (row.Kind, row.Requester)));

        // Each wait was confirmed by the app, so the bridge should leave its own log empty.
        Assert.Empty(harness.AuditLines());
        var lines = File.ReadAllLines(appLog).Select(Line).ToList();
        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.Equal((AuditTools.WaitForUnlock, "denied", "timed-out"), (Text(line, "tool"), Text(line, "decision"), Text(line, "method"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStatusCheckTheLockedAppLeavesUnanswered_KeepsTheRequestWaiting_AndTheCallEndsInOneRecord(bool unlocked)
    {
        await using var approver = new FakeApprover();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        var appLog = Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app-audit.jsonl");
        Assert.True(AuditLog.TryOpen(appLog, TimeProvider.System, out var log, out var error), error);
        using var opened = log;
        var waiting = new WaitingToUnlock(clock, () => log);
        using var app = new LockedAppDroppingOneReply(harness.LockedAppName!, VaultIdentity.Of(Path.GetDirectoryName(harness.AuditPath)!, harness.VaultPath), waiting, "wait-state");

        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();

        // The check after the dropped one is answered while the call still waits, so the drop alone ended nothing.
        await Eventually.HoldsAsync(() => app.AnsweredAfterTheDrop > 0, _wait, "no status check was answered after the dropped one");
        Assert.False(asking.IsCompleted, "the call ended on one unanswered status check");
        Assert.Single(waiting.Waiting);

        if (unlocked)
        {
            approver.Start();
            waiting.Unlocked(harness.VaultPath);
        }
        else
        {
            clock.Advance(WaitingToUnlock.Expiry);
        }

        var result = await asking.WaitAsync(_wait, Token);

        // The app records both the unlocked request and the expired wait, so the bridge adds no duplicate.
        Assert.Empty(harness.AuditLines());
        var lines = File.ReadAllLines(appLog).Select(Line).ToList();

        if (unlocked)
        {
            Assert.Single(approver.Received);
            Assert.NotEqual(ToolText.AppLocked, TextOf(result));
            Assert.Empty(lines);
        }
        else
        {
            Assert.Empty(approver.Received);
            Assert.Equal(ToolText.AppLocked, TextOf(result));
            var line = Assert.Single(lines);
            Assert.Equal((AuditTools.WaitForUnlock, "denied", "timed-out"), (Text(line, "tool"), Text(line, "decision"), Text(line, "method")));
        }
    }

    /// <summary>Drops the first selected status, withdrawal progress or write confirmation.</summary>
    private sealed class LockedAppDroppingOneReply : IDisposable
    {
        private readonly KnockListener _listener;
        private int _dropped;
        private int _answeredAfterTheDrop;

        public LockedAppDroppingOneReply(string name, VaultIdentity vault, WaitingToUnlock waiting, string kind, bool dropProgress = false) =>
            _listener = new KnockListener(name, (pipe, stop) => EndpointLines.AnswerAsync(pipe, line => Answer(line, vault, waiting, kind, dropProgress), TimeSpan.FromSeconds(1), TimeProvider.System, stop), _ => { });

        public int AnsweredAfterTheDrop => Volatile.Read(ref _answeredAfterTheDrop);

        public void Dispose() => _listener.Dispose();

        private JsonObject Answer(JsonObject line, VaultIdentity vault, WaitingToUnlock waiting, string kind, bool dropProgress)
        {
            var reply = LockedAppEndpoint.Answer(line, vault, waiting);
            if (EndpointLines.Text(line, "kind") == kind)
            {
                var progress = kind == "cancel-wait" && EndpointLines.Text(reply, "state") == nameof(UnlockWaitState.Waiting);
                if (progress == dropProgress && Interlocked.Exchange(ref _dropped, 1) == 0)
                {
                    throw new IOException("dropped on purpose");
                }

                // A retry may see several progress updates. Only the final receipt confirms the write.
                if (Volatile.Read(ref _dropped) != 0 && (kind != "cancel-wait" || reply["recorded"]?.GetValue<bool>() is true))
                {
                    Interlocked.Increment(ref _answeredAfterTheDrop);
                }
            }

            return reply;
        }
    }

    [Fact]
    public async Task ARequestTheLockedAppHoldsNoMoreOf_IsRefusedAtOnce_AndTheBridgeRecordsIt()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);

        for (var i = 0; i < WaitingToUnlock.MostPerRequester; i++)
        {
            Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Agent, McpHarness.ClientLabel, VaultIdentity.Of(Path.GetDirectoryName(harness.AuditPath)!, harness.VaultPath), "a value", out _));
        }

        var result = await client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token);

        Assert.Equal(ToolText.AppLocked, TextOf(result));
        var line = Line(Assert.Single(harness.AuditLines()));
        Assert.Equal((AuditTools.Credential, "no-approver"), (Text(line, "tool"), Text(line, "method")));
    }

    [Fact]
    public async Task AListingAcrossVaults_WaitsForNoLockedVaultWhileAnotherAnswers_AndForEachLockedOneWhenNoneCan()
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock);
        using var personal = ListenFor(harness, "Personal", waiting, TimeProvider.System);
        using var acme = ListenFor(harness, "Acme", waiting, TimeProvider.System);

        harness.OwnerOf("Personal").Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        harness.OwnerOf("Personal").StartApproving();
        var answered = await client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token).AsTask().WaitAsync(_wait, Token);

        Assert.False(answered.IsError, TextOf(answered));
        Assert.Equal(["item names"], waiting.Waiting.Select(row => row.Asked));
        waiting.Lock();

        await harness.OwnerOf("Personal").DisposeAsync();
        var asking = client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 2, _wait, "the locked vaults never both waited on their unlock screens");
        Assert.False(asking.IsCompleted, "the listing ended while every vault it reaches waited");
        clock.Advance(WaitingToUnlock.Expiry);

        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
    }

    /// <summary>A vault another program saved is asked to wait for its reload only when no other vault answers, as a locked one is.</summary>
    [Fact]
    public async Task AListingAcrossVaults_WaitsForAVaultsReloadOnlyWhenNoneAnswers()
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        var client = await harness.StartAsync();
        var personal = harness.OwnerOf("Personal");
        var acme = harness.OwnerOf("Acme");
        personal.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        acme.Names = new NamesReply(false, [], "the vault changed", true) { Refusal = AuditMethod.VaultChanged };
        personal.StartApproving();
        acme.StartApproving();

        Assert.False((await client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token).AsTask().WaitAsync(_wait, Token)).IsError);
        Assert.Equal([false], acme.ListingsReceived.Select(listing => listing.Waits));

        personal.Names = acme.Names;
        Assert.True((await client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token).AsTask().WaitAsync(_wait, Token)).IsError);
        Assert.Equal([false, false, true], acme.ListingsReceived.Select(listing => listing.Waits));
        Assert.Equal([false, false, true], personal.ListingsReceived.Select(listing => listing.Waits));
    }

    [Fact]
    public async Task ARequestThatWaits_GoesOnUnderTheUsualRules_OnceTheVaultIsUnlocked()
    {
        await using var approver = new FakeApprover();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var client = await harness.StartAsync();
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);

        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1, _wait, "the request never waited on the unlock screen");
        Assert.Empty(approver.Received);

        approver.Start();
        waiting.Unlocked(harness.VaultPath);
        var result = await asking.WaitAsync(_wait, Token);

        Assert.Single(approver.Received);
        Assert.DoesNotContain("keypaste app is open", TextOf(result), StringComparison.Ordinal);
        Assert.Empty(waiting.Waiting);
    }

    /// <summary>The unlock's wait is part of the agent's call, so the app is told how much of the call is gone.</summary>
    [Fact]
    public async Task ARequestThatWaited_TellsTheAppForHowLong()
    {
        await using var approver = new FakeApprover();
        var clock = new ManualClock();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true, Clock = clock };
        var client = await harness.StartAsync();
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1 && clock.PendingTimers >= 2, _wait, "the request never waited on the unlock screen");

        approver.Start();
        // Unlocked first: the bridge looks again only as this clock moves, and it moves once.
        waiting.Unlocked(harness.VaultPath);
        clock.Advance(TimeSpan.FromSeconds(5));
        await asking.WaitAsync(_wait, Token);
        await client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask().WaitAsync(_wait, Token);

        Assert.InRange(approver.Attached.First().Waited, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.Zero, approver.Attached.Last().Waited);
    }

    [Fact]
    public async Task WithKeypasteClosed_ARequestStartsTheAppBesideTheBridgeOnce_WaitsOnItsUnlockScreen_AndGoesOnOnceUnlocked_S0008c()
    {
        await using var approver = new FakeApprover();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = new FakeAppStarter(() => Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System));
        harness.ClosedApp = new ClosedApp(app, Path.GetDirectoryName(harness.AuditPath)!, TimeProvider.System);
        var client = await harness.StartAsync();

        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1, _wait, "the request never waited on the started app's unlock screen");
        Assert.Equal(1, app.Starts);
        Assert.Empty(approver.Received);

        approver.Start();
        waiting.Unlocked(harness.VaultPath);
        var result = await asking.WaitAsync(_wait, Token);

        // The request reached the owner the unlock started, which answered it under its usual rules.
        Assert.Single(approver.Received);
        Assert.NotEqual(ToolText.AppNotStarted, TextOf(result));
        Assert.Equal([harness.VaultPath], app.Vaults);
        Assert.DoesNotContain("keypaste app is open", TextOf(result), StringComparison.Ordinal);
        Assert.Equal(1, app.Starts);
    }

    [Fact]
    public async Task WithKeypasteClosed_AStartThatFails_RefusesSayingKeypasteDidNotOpen_AndTheBridgeRecordsItAsToday_S0008c()
    {
        await using var harness = WithNobodyHoldingTheVault();
        using var app = new FakeAppStarter(() => null, fails: "no such file");
        harness.ClosedApp = new ClosedApp(app, Path.GetDirectoryName(harness.AuditPath)!, TimeProvider.System);
        var client = await harness.StartAsync();

        var result = await client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.AppNotStarted, TextOf(result));
        Assert.Equal(1, app.Starts);
        var line = Assert.Single(harness.AuditLines());
        Assert.Contains(_nobody, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterAnUninstall_ARequestStartsNothing_AndIsRefusedAsWithKeypasteClosed_T81()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var app = new FakeAppStarter(() => null);
        harness.ClosedApp = new ClosedApp(app, home, TimeProvider.System);
        UninstalledMark.Leave(home, new DateTimeOffset(2026, 7, 26, 14, 3, 11, TimeSpan.Zero));
        var client = await harness.StartAsync();

        var result = await client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.NoApprover, TextOf(result));
        Assert.Equal(0, app.Starts);
    }

    /// <summary>For a moment after a lock the app still has the vault, saving, and doesn't listen yet: a request then waits on its unlock screen as a later one does.</summary>
    [Fact]
    public async Task AnAppThatListensAMomentAfterItsLock_HoldsTheRequestThatCameBefore()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        Assert.True(VaultClaim.TryAcquire(Path.GetDirectoryName(harness.AuditPath)!, harness.VaultPath, OwnerKind.DesktopApp, out var held, out _));
        using var claim = held;
        var waiting = new WaitingToUnlock(TimeProvider.System);

        TaskCompletionSource foundNobody = new(TaskCreationOptions.RunContinuationsAsynchronously), listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.AfterFailedConnect = () =>
        {
            foundNobody.TrySetResult();
            return listening.Task.WaitAsync(_wait, Token);
        };

        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await foundNobody.Task.WaitAsync(_wait, Token);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);
        listening.SetResult();

        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1, _wait, "the request never waited on the unlock screen");
        waiting.Refuse(waiting.Waiting[0].Token);
        await asking.WaitAsync(_wait, Token);
    }

    /// <summary>
    /// An app that is there and turns the bridge away, with the vault unlocked or locked in it, or has the vault and listens nowhere (null): every way of asking is refused saying so,
    /// never that no app has the vault, with no second app started and nothing named that an agent could act on.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AnAppOutOfReach_IsSaidToBe_AndNothingIsReleasedOrStarted(bool? unlocked)
    {
        var pipe = ServedOwner.NewPipeName();
        await using var harness = new McpHarness(pipe) { InItsOwnHome = true };
        using var starter = new FakeAppStarter(() => null);
        harness.ClosedApp = new ClosedApp(starter, Path.GetDirectoryName(harness.AuditPath)!, TimeProvider.System);
        var client = await harness.StartAsync();
        using var app = unlocked is { } open ? new RefusingPipe(open ? pipe : harness.LockedAppName!) : null;
        VaultClaim? held = null;
        Assert.True(unlocked is not null || VaultClaim.TryAcquire(Path.GetDirectoryName(harness.AuditPath)!, harness.VaultPath, OwnerKind.DesktopApp, out held, out _));
        using var claim = held;
        List<CallToolResult> results = [];

        foreach (var tool in new[] { AuditTools.Credential, AuditTools.Run, AuditTools.Save, AuditTools.ItemChange, AuditTools.List })
        {
            var arguments = tool == AuditTools.List ? null : tool == AuditTools.Run ? Run(harness) : Arguments(tool, harness);
            results.Add(await client.CallToolAsync(ToolFor(tool), arguments, cancellationToken: Token));
        }

        Assert.All(results, result =>
        {
            var said = TextOf(result);
            Assert.True(result.IsError);
            Assert.Contains("can't reach the keypaste app", said, StringComparison.Ordinal);
            Assert.DoesNotContain("does not have this vault", said, StringComparison.Ordinal);
            Assert.DoesNotContain(pipe, said, StringComparison.Ordinal);
            Assert.DoesNotContain(harness.VaultPath, said, StringComparison.Ordinal);
        });
        Assert.All(harness.AuditLines(), line =>
        {
            Assert.Contains("\"no-approver\"", line, StringComparison.Ordinal);
            Assert.DoesNotContain(_nobody, line, StringComparison.Ordinal);
        });
        Assert.Equal(results.Count, harness.AuditLines().Length);
        Assert.Equal(0, starter.Starts);
    }

    /// <summary>A request for an attachment, which the log writes as one for a value.</summary>
    private const string _attachment = "attachment";

    /// <summary>The tool that makes a kind of request, named by the log's word for it.</summary>
    private static string ToolFor(string kind) => kind switch
    {
        AuditTools.List or AuditTools.Find => ToolText.FindToolName,
        AuditTools.Run => ToolText.RunToolName,
        AuditTools.Save => ToolText.SaveToolName,
        AuditTools.ItemChange => ToolText.ChangeToolName,
        _ => ToolText.AskToolName,
    };

    private static Dictionary<string, object?> Arguments(string tool, McpHarness harness)
    {
        const string entry = "env/dev/STRIPE_KEY";
        const string reason = "deploy the billing service to staging";
        return tool switch
        {
            _attachment => new() { ["ids"] = new[] { entry + "#attachment/certificate.pem" }, ["reason"] = reason },
            AuditTools.Run => Run(harness),
            AuditTools.Set => new() { ["ids"] = new[] { entry, "env/dev/STRIPE_WEBHOOK" }, ["reason"] = reason },
            AuditTools.Save => new() { ["item"] = entry, ["field"] = "password", ["reason"] = reason },
            AuditTools.Value => new() { ["ids"] = new[] { "kp://acme/dev/STRIPE_KEY" }, ["reason"] = reason },
            AuditTools.ItemChange => new() { ["id"] = entry, ["do"] = "expire", ["reason"] = reason },
            AuditTools.List => [],
            AuditTools.Find => new() { ["text"] = "stripe" },
            _ => Credential,
        };
    }

    private static async Task SendAsync(HarnessChannels channels, object message)
    {
        await channels.ClientWrites.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(message), Token);
        await channels.ClientWrites.WriteAsync("\n"u8.ToArray(), Token);
        await channels.ClientWrites.FlushAsync(Token);
    }

    private static async Task InitializeAsync(HarnessChannels channels)
    {
        using var reader = new StreamReader(channels.ClientReads, leaveOpen: true);
        await SendAsync(channels, new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = McpHarness.ClientName, version = McpHarness.ClientVersion } } });
        await reader.ReadLineAsync(Token);
        await SendAsync(channels, new { jsonrpc = "2.0", method = "notifications/initialized" });
    }

    /// <remarks>The SDK's client never tells a server it gave up, so the notification a real client sends is written by hand, as <c>OneLinePerRequestTests</c> writes it.</remarks>
    [Theory]
    [InlineData(AuditTools.Credential, false)]
    [InlineData(AuditTools.Save, false)]
    [InlineData(AuditTools.Value, false)]
    [InlineData(AuditTools.ItemChange, false)]
    [InlineData(AuditTools.Credential, true)]
    [InlineData(_attachment, true)]
    [InlineData(AuditTools.Run, true)]
    [InlineData(AuditTools.Set, true)]
    [InlineData(AuditTools.Save, true)]
    [InlineData(AuditTools.Value, true)]
    [InlineData(AuditTools.ItemChange, true)]
    [InlineData(AuditTools.List, true)]
    [InlineData(AuditTools.Find, true)]
    public async Task ACallCancelledWhileItWaits_EndsAtOnce_WithOneRecord(string tool, bool reachable)
    {
        await using var harness = WithNobodyHoldingTheVault();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var starter = new FakeAppStarter(() => null);
        harness.ClosedApp = new ClosedApp(starter, home, TimeProvider.System);
        var channels = harness.Serve();
        var clock = new ManualClock();
        Assert.True(AuditLog.TryOpen(harness.AuditPath, TimeProvider.System, out var log, out var error), error);
        using var opened = log;
        var waiting = new WaitingToUnlock(clock, () => log);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = reachable
            ? LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, _ => delivered.SetResult(), _ => { })
            : null;

        await InitializeAsync(channels);
        var arguments = Arguments(tool, harness);
        await SendAsync(channels, new { jsonrpc = "2.0", id = 9, method = "tools/call", @params = new { name = ToolFor(tool), arguments } });

        if (reachable)
        {
            await delivered.Task.WaitAsync(_wait, Token);
            Assert.Single(waiting.Waiting);
        }
        else
        {
            await Eventually.HoldsAsync(() => starter.Starts == 1, _wait, "the bridge never tried to reach the app");
        }

        await SendAsync(channels, new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 9, reason = "the client gave up" } });

        await Eventually.HoldsAsync(() => harness.CallsEnded == 1, _wait, "the bridge kept the cancelled call waiting");
        var immediate = harness.AuditLines();
        var stillWaiting = waiting.Waiting;
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Single(harness.AuditLines().Select(line => Text(Line(line), "method")));
        var record = Line(Assert.Single(immediate));
        Assert.Equal((reachable ? AuditTools.WaitForUnlock : tool, "denied", "cancelled"),
            (Text(record, "tool"), Text(record, "decision"), Text(record, "method")));
        Assert.Empty(stillWaiting);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public async Task ACallWhoseFirstReplyCouldNotBeWritten_RecoversOneRecordWithoutStartingAnotherWait(bool cancelled, bool canStart, bool writeFails)
    {
        await using var harness = WithNobodyHoldingTheVault();
        harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var starter = new FakeAppStarter(() => null);
        if (canStart)
        {
            harness.ClosedApp = new ClosedApp(starter, home, TimeProvider.System);
        }

        var client = await harness.StartAsync();
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<UnlockWaitEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting.Changed += (_, _) =>
        {
            if (holding.TrySetResult() && !resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The admission reply was never released.");
            }
        };
        waiting.Ended += (_, result) => ended.TrySetResult(result.End);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, _ => { }, _ => { }, clock);
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        try
        {
            await holding.Task.WaitAsync(_wait, Token);
            if (cancelled)
            {
                await harness.EndInputAsync();
            }

            if (writeFails)
            {
                log.Dispose();
            }

            clock.Advance(TimeSpan.FromSeconds(1));
        }
        finally
        {
            resume.TrySetResult();
        }

        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        Assert.Equal(UnlockWaitEnd.Withdrawn, await ended.Task.WaitAsync(_wait, Token));
        Assert.Empty(waiting.Waiting);
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Equal(writeFails ? [] : new[] { "cancelled" }, log.Lines().Select(line => Text(line, "method")));
        Assert.Equal(writeFails ? new[] { "failed" } : [], harness.AuditLines().Select(line => Text(Line(line), "method")));
        Assert.Equal(0, starter.Starts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingInputAfterAdmission_WithACancellationReplyLost_LeavesOneAppRecord(bool dropProgress)
    {
        await using var harness = WithNobodyHoldingTheVault();
        harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        using var app = new LockedAppDroppingOneReply(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, "cancel-wait", dropProgress);
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1, _wait, "the call was never held");

        await harness.EndInputAsync();

        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        Assert.Equal(1, app.AnsweredAfterTheDrop);
        Assert.Empty(waiting.Waiting);
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Empty(harness.AuditLines());
        Assert.Equal("cancelled", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    [Theory]
    [InlineData("cancel", "cancelled", null)]
    [InlineData("unlock", null, "cancelled")]
    [InlineData("unlock-stop", null, "cancelled")]
    [InlineData("stop", "cancelled", null)]
    [InlineData("stop-blocked-bridge", "cancelled", null)]
    [InlineData("stop-polling", null, "no-approver")]
    [InlineData("stop-lock", "vault-locked", null)]
    [InlineData("close", "vault-locked", null)]
    [InlineData("closed-log", null, "failed")]
    [InlineData("close-closed-log", null, "failed")]
    [InlineData("blocked-app", "cancelled", null)]
    [InlineData("expired-closed-log", null, "failed")]
    public async Task AWaitEndingAcrossUnlockOrShutdown_HasOneRecord(string transition, string? appMethod, string? bridgeMethod)
    {
        await using var harness = WithNobodyHoldingTheVault();
        if (transition == "blocked-app")
        {
            harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        }

        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, _ => delivered.SetResult(), _ => { });
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await delivered.Task.WaitAsync(_wait, Token);

        using var blocked = transition switch
        {
            "stop-blocked-bridge" => AuditLog.AcquireWriteLock(harness.AuditPath),
            "blocked-app" => AuditLog.AcquireWriteLock(log.Path),
            _ => null,
        };
        if (transition is "stop-blocked-bridge" or "blocked-app")
        {
            Assert.NotNull(blocked);
        }

        if (transition is "unlock" or "unlock-stop")
        {
            waiting.Unlocked(harness.VaultPath);
        }

        if (transition is "stop" or "stop-lock" or "unlock-stop" or "stop-blocked-bridge" or "stop-polling")
        {
            app.Dispose();
        }

        if (transition == "stop-lock")
        {
            waiting.Lock();
        }

        if (transition is "closed-log" or "expired-closed-log" or "close-closed-log")
        {
            log.Dispose();
        }

        if (transition is "close" or "close-closed-log")
        {
            await Task.Run(waiting.Close, Token).WaitAsync(_wait, Token);
            app.Dispose();
        }

        if (transition == "expired-closed-log")
        {
            clock.Advance(WaitingToUnlock.Expiry);
        }
        else if (transition != "stop-polling")
        {
            await harness.EndInputAsync();
        }

        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        if (transition == "blocked-app")
        {
            // The bridge left the line to the app, which writes it once the log is free.
            Assert.Empty(log.Lines());
            blocked!.Dispose();
            await Eventually.HoldsAsync(() => log.FinishedLines() == 1, _wait, "the owed line was never written");
        }

        var remaining = waiting.Waiting.Count;
        clock.Advance(WaitingToUnlock.Expiry);
        var appLines = log.Lines();
        var bridgeLines = harness.AuditLines().Select(Line).ToArray();
        Assert.Equal(appMethod is null ? [] : new[] { appMethod }, appLines.Select(line => Text(line, "method")));
        Assert.Equal(bridgeMethod is null ? [] : new[] { bridgeMethod }, bridgeLines.Select(line => Text(line, "method")));
        Assert.Equal(0, remaining);
        var record = Assert.Single(appLines.Concat(bridgeLines));
        Assert.Equal((appMethod is null ? AuditTools.Credential : AuditTools.WaitForUnlock, "denied"),
            (Text(record, "tool"), Text(record, "decision")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AnAgentCanCollectItsOwnRecord_WhileAnotherWaitIsStillEnding(bool terminalFirst, bool expiring)
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var clock = new ManualClock();
        var vault = VaultIdentity.Of(home, harness.VaultPath);
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var delivered = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, vault, waiting, held => delivered.TrySetResult(held), _ => { });
        void AddTerminal() => Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", vault, "a value", out _));
        if (terminalFirst)
        {
            AddTerminal();
        }

        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        var row = await delivered.Task.WaitAsync(_wait, Token);
        if (!terminalFirst)
        {
            AddTerminal();
        }

        var terminalWriting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        log.Log.AppendFinished += _ =>
        {
            if (Interlocked.Increment(ref writes) == (terminalFirst ? 1 : 2))
            {
                terminalWriting.SetResult();
                if (!resume.Task.Wait(_wait))
                {
                    throw new TimeoutException("The terminal write was never released.");
                }
            }
        };

        var ending = Task.Run(() =>
        {
            if (expiring)
            {
                clock.Advance(WaitingToUnlock.Expiry);
            }
            else
            {
                waiting.Close();
            }
        }, Token);

        try
        {
            await terminalWriting.Task.WaitAsync(_wait, Token);
            await harness.EndInputAsync();
            Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
            Assert.True(waiting.AgentRecord(row.Token, vault.Key));
            Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(row.Token));
            Assert.Empty(harness.AuditLines());
        }
        finally
        {
            resume.TrySetResult();
            await ending.WaitAsync(_wait, Token);
        }

        Assert.Empty(waiting.Waiting);
        Assert.Equal(2, log.Lines().Count);
        Assert.All(log.Lines(), line => Assert.Equal(expiring ? "timed-out" : "vault-locked", Text(line, "method")));
        Assert.Empty(harness.AuditLines());
    }

    [Fact]
    public async Task AStillWritingApp_RetainsTheCancelledWaitWithoutAClaimThatItFinished()
    {
        await using var harness = WithNobodyHoldingTheVault();
        harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var clock = new ManualClock();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new WaitingToUnlock(clock, () =>
        {
            writing.TrySetResult();
            if (!resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The app write was never released.");
            }

            return log.Log;
        });
        var delivered = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, held => delivered.TrySetResult(held), _ => { });
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        var row = await delivered.Task.WaitAsync(_wait, Token);
        var refusing = Task.Run(() => waiting.Refuse(row.Token), Token);
        try
        {
            await writing.Task.WaitAsync(_wait, Token);
            await harness.EndInputAsync();
            var result = await asking.WaitAsync(_wait, Token);
            Assert.True(result.IsError);
            Assert.Equal(ToolText.AuditPending, TextOf(result));
            Assert.Null(waiting.AgentRecord(row.Token, row.VaultKey));
            Assert.Empty(harness.AuditLines());
        }
        finally
        {
            resume.TrySetResult();
            await refusing.WaitAsync(_wait, Token);
        }

        Assert.Empty(waiting.Waiting);
        Assert.Equal("cancelled", Text(Assert.Single(log.Lines()), "method"));
        Assert.Empty(harness.AuditLines());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConsecutiveCancellations_KeepEverySlotFreeEvenWhenTheBridgeMustFindTheVault(bool explicitVault)
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        var channels = harness.Serve();
        var clock = new ManualClock();
        using var log = new OwnerLog(Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app"));
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        using var personal = ListenFor(harness, "Personal", waiting, TimeProvider.System);

        await InitializeAsync(channels);
        var args = Credential;
        if (explicitVault)
        {
            args["vault"] = "Personal";
        }

        for (var call = 1; call <= WaitingToUnlock.MostPerRequester; call++)
        {
            var id = 10 + call;
            await SendAsync(channels, new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name = ToolText.AskToolName, arguments = args } });
            await Eventually.HoldsAsync(() => waiting.Waiting.Any(row => row.Asked == "a value"), _wait, "the request never waited");
            await SendAsync(channels, new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = id, reason = "the client gave up" } });
            await Eventually.HoldsAsync(() => harness.CallsEnded == call, _wait, "the cancelled request never ended");
            Assert.Empty(waiting.Waiting);
        }

        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Empty(harness.AuditLines());
        var methods = log.Lines().Select(line => Text(line, "method"));
        Assert.Equal(Enumerable.Repeat("cancelled", WaitingToUnlock.MostPerRequester), methods);
    }

    [Theory]
    [InlineData(AuditTools.List, true, false)]
    [InlineData(AuditTools.List, false, false)]
    [InlineData(AuditTools.Find, true, false)]
    [InlineData(AuditTools.Find, false, false)]
    [InlineData(AuditTools.Find, false, true)]
    public async Task ACancellationDuringAMixedLookup_WithdrawsTheNoticeAndKeepsOneRecordPerVault(string tool, bool resumeEarly, bool writeFails)
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        if (!resumeEarly)
        {
            harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        }

        var personal = harness.OwnerOf("Personal");
        personal.Names = new NamesReply(true, [], string.Empty, true);
        personal.Found = new FindReply(true, [], string.Empty, true);
        personal.StartApproving();
        var channels = harness.Serve();
        var clock = new ManualClock();
        using var app = new OwnerLog(Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app"));
        var waiting = new WaitingToUnlock(clock, () => writeFails ? null : app.Log);
        using var acme = ListenFor(harness, "Acme", waiting, TimeProvider.System);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<UnlockWaitEnded>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting.Ended += (_, result) => ended.TrySetResult(result);
        waiting.Changed += (_, _) =>
        {
            if (held.TrySetResult() && !resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The delayed response was never resumed.");
            }
        };

        await InitializeAsync(channels);
        object arguments = tool == AuditTools.List ? new { } : new { text = "acme" };
        await SendAsync(channels, new { jsonrpc = "2.0", id = 9, method = "tools/call", @params = new { name = ToolFor(tool), arguments } });
        string token;
        try
        {
            await held.Task.WaitAsync(_wait, Token);
            token = Assert.Single(waiting.Waiting).Token;
            await SendAsync(channels, new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 9, reason = "the client gave up" } });
            if (resumeEarly)
            {
                await harness.Cancelled.Task.WaitAsync(_wait, Token);
            }
            else
            {
                await Eventually.HoldsAsync(() => harness.CallsEnded == 1, _wait, "the cancelled call never finished");
            }
        }
        finally
        {
            resume.TrySetResult();
        }

        await Eventually.HoldsAsync(() => harness.CallsEnded == 1, _wait, "the cancelled call never finished");
        await LockedAppEndpoint.StateAsync(acme.Name, token, Token);
        clock.Advance(WaitingToUnlock.Expiry);
        var result = await ended.Task.WaitAsync(_wait, Token);
        Assert.Equal(UnlockWaitEnd.Cancelled, result.End);
        Assert.Empty(waiting.Waiting);
        Assert.Equal(1, personal.ListingsReceived.Count + personal.SearchesReceived.Count);
        var row = result.Request;
        Assert.Equal<(string?, string?)>(writeFails ? [] : [(row.VaultKey, "cancelled")], app.Lines().Select(line => (Text(line, "vault"), Text(line, "method"))));
        Assert.Equal<(string?, string?)>(writeFails ? [(row.VaultKey, "failed")] : [], harness.AuditLines().Select(Line).Select(line => (Text(line, "vault"), Text(line, "method"))));
    }

    private static void AnswerLookup(FakeApprover owner)
    {
        var listed = new ListedEntry(new EntryName("env/dev", _lookupTitle), ["password"], []);
        owner.Names = new NamesReply(true, [listed], string.Empty, true);
        owner.Found = new FindReply(true, [new FoundAccess(new IndexedEntry(listed, ItemKind.Login, null, null), [])], string.Empty, true);
    }

    private static void AssertLookupWithdrawn(CallToolResult result)
    {
        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
        var text = TextOf(result);
        Assert.Contains("withdrawn", text, StringComparison.Ordinal);
        Assert.DoesNotContain(_lookupTitle, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AuditTools.List)]
    [InlineData(AuditTools.Find)]
    public async Task ClosingInputDuringDelivery_WithdrawsEveryLockedNoticeAndWithholdsTheOpenVaultsNames(string tool)
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme", "Shared");
        harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        var personal = harness.OwnerOf("Personal");
        AnswerLookup(personal);
        personal.StartApproving();
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        using var app = new OwnerLog(Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app"));
        var waiting = new WaitingToUnlock(clock, () => app.Log);
        using var acme = ListenFor(harness, "Acme", waiting, TimeProvider.System);
        using var shared = ListenFor(harness, "Shared", waiting, TimeProvider.System);
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notifications = 0;
        waiting.Changed += (_, _) =>
        {
            if (Interlocked.Increment(ref notifications) == 2)
            {
                both.TrySetResult();
                if (!resume.Task.Wait(_wait))
                {
                    throw new TimeoutException("The second notice was never released.");
                }
            }
        };

        var lookup = client.CallToolAsync(ToolFor(tool), Arguments(tool, harness), cancellationToken: Token).AsTask();
        try
        {
            await both.Task.WaitAsync(_wait, Token);
            var keys = waiting.Waiting.Select(row => row.VaultKey).Order().ToArray();
            Assert.Equal(2, keys.Length);
            Assert.NotEqual(keys[0], keys[1]);
            await harness.EndInputAsync();
            var result = await lookup.WaitAsync(_wait, Token);
            AssertLookupWithdrawn(result);
            Assert.Empty(waiting.Waiting);
            Assert.Equal(1, personal.ListingsReceived.Count + personal.SearchesReceived.Count);
            Assert.Empty(harness.AuditLines());
            clock.Advance(WaitingToUnlock.Expiry);
            var lines = app.Lines();
            Assert.Equal(keys, lines.Select(line => Text(line, "vault")).Order());
            Assert.All(lines, line => Assert.Equal("cancelled", Text(line, "method")));
        }
        finally
        {
            resume.TrySetResult();
        }
    }

    [Theory]
    [InlineData(AuditTools.List, true, true)]
    [InlineData(AuditTools.List, true, false)]
    [InlineData(AuditTools.List, false, true)]
    [InlineData(AuditTools.Find, true, true)]
    [InlineData(AuditTools.Find, true, false)]
    [InlineData(AuditTools.Find, false, true)]
    public async Task AfterOneVaultAnswers_AWithdrawnLookupReturnsNoNames(string tool, bool cancel, bool canWrite)
    {
        await using var harness = McpHarness.OfVaults("North", "South");
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var waiting = new WaitingToUnlock(clock, () => canWrite ? log.Log : null);
        using var north = ListenFor(harness, "North", waiting, TimeProvider.System);
        using var south = ListenFor(harness, "South", waiting, TimeProvider.System);
        var owner = harness.OwnerOf("North");
        AnswerLookup(owner);
        var lookup = client.CallToolAsync(ToolFor(tool), Arguments(tool, harness), cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 2, _wait, "both waits missing");
        owner.StartApproving();
        waiting.Unlocked(harness.VaultPath);
        await Eventually.HoldsAsync(() => owner.ListingsReceived.Count + owner.SearchesReceived.Count == 1, _wait, "first owner did not answer");
        // Leave the bridge two status periods to collect this reply while the other vault still waits.
        await Task.Delay(UnlockHold.Poll + UnlockHold.Poll, Token);
        Assert.False(lookup.IsCompleted);
        var held = Assert.Single(waiting.Waiting);
        if (cancel)
        {
            await harness.EndInputAsync();
        }
        else
        {
            waiting.Refuse(held.Token);
        }

        var result = await lookup.WaitAsync(_wait, Token);
        clock.Advance(WaitingToUnlock.Expiry);
        var bridge = harness.AuditLines().Select(Line).ToList();
        var line = Assert.Single(log.Lines().Concat(bridge));
        Assert.Equal(held.VaultKey, Text(line, "vault"));
        Assert.Equal(canWrite ? "cancelled" : "failed", Text(line, "method"));
        Assert.Equal("denied", Text(line, "decision"));
        Assert.Equal(!canWrite, bridge.Count > 0);
        Assert.Empty(waiting.Waiting);
        Assert.Equal(1, owner.ListingsReceived.Count + owner.SearchesReceived.Count);
        if (cancel)
        {
            AssertLookupWithdrawn(result);
        }
        else
        {
            Assert.False(result.IsError, TextOf(result));
            Assert.Contains(_lookupTitle, TextOf(result), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(AuditTools.List, true)]
    [InlineData(AuditTools.List, false)]
    [InlineData(AuditTools.Find, true)]
    [InlineData(AuditTools.Find, false)]
    public async Task ACompletedMixedLookup_LeavesANoticeWithoutAnotherAuditLine(string tool, bool expires)
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        var personal = harness.OwnerOf("Personal");
        AnswerLookup(personal);
        personal.StartApproving();
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        using var app = new OwnerLog(Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app"));
        var waiting = new WaitingToUnlock(clock, () => app.Log);
        using var acme = ListenFor(harness, "Acme", waiting, TimeProvider.System);

        var result = await client.CallToolAsync(ToolFor(tool), Arguments(tool, harness), cancellationToken: Token).AsTask().WaitAsync(_wait, Token);
        Assert.False(result.IsError, TextOf(result));
        Assert.Contains(_lookupTitle, TextOf(result), StringComparison.Ordinal);
        Assert.Equal(1, personal.ListingsReceived.Count + personal.SearchesReceived.Count);
        var row = Assert.Single(waiting.Waiting);
        Assert.Equal("item names", row.Asked);
        if (expires)
        {
            clock.Advance(WaitingToUnlock.Expiry);
        }
        else
        {
            waiting.Refuse(row.Token);
        }

        Assert.Empty(waiting.Waiting);
        var line = Line(Assert.Single(harness.AuditLines()));
        Assert.Equal((row.VaultKey, tool, "no-approver"), (Text(line, "vault"), Text(line, "tool"), Text(line, "method")));
        Assert.Empty(app.Lines());
    }

    [Fact]
    public async Task ACallCancelledDuringRouting_LeavesNoWaitOnAnotherVault()
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        var personal = harness.OwnerOf("Personal");
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        personal.DropListingOnce = () =>
        {
            reached.TrySetResult();
            if (!resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The routing lookup was never released.");
            }
        };
        personal.StartApproving();
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        using var app = new OwnerLog(Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app"));
        var waiting = new WaitingToUnlock(clock, () => app.Log);
        using var acme = ListenFor(harness, "Acme", waiting, TimeProvider.System);

        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        try
        {
            await reached.Task.WaitAsync(_wait, Token);
            await harness.EndInputAsync();
        }
        finally
        {
            resume.TrySetResult();
        }

        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        Assert.Empty(waiting.Waiting);
        Assert.Empty(personal.Received);
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Empty(app.Lines());
        var line = Line(Assert.Single(harness.AuditLines()));
        Assert.Equal(("cancelled", null), (Text(line, "method"), Text(line, "vault")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingInputAfterRouting_LeavesOnlyTheAppsCancellation(bool explicitVault)
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme");
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        using var log = new OwnerLog(Path.Combine(Path.GetDirectoryName(harness.AuditPath)!, "app"));
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        using var personal = ListenFor(harness, "Personal", waiting, TimeProvider.System);
        var args = Credential;
        if (explicitVault)
        {
            args["vault"] = "Personal";
        }

        var asking = client.CallToolAsync(ToolText.AskToolName, args, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Any(row => row.Asked == "a value"), _wait, "never held the request");

        await harness.EndInputAsync();
        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        var remaining = waiting.Waiting.Select(row => row.Asked).ToArray();
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Empty(harness.AuditLines());
        Assert.Equal(["cancelled"], log.Lines().Select(line => Text(line, "method")));
        Assert.Empty(remaining);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWithdrawalWithASlowWrite_StaysWithTheAppEvenIfItStopsListening(bool stopVault)
    {
        await using var harness = WithNobodyHoldingTheVault();
        harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        var clock = new ManualClock();
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<UnlockWaitEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting.Ended += (_, result) => ended.TrySetResult(result.End);
        log.Log.AppendFinished += _ =>
        {
            writing.TrySetResult();
            if (!resume.Task.Wait(_wait))
            {
                throw new TimeoutException("Did not release the cancellation writer.");
            }
        };
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, held => delivered.TrySetResult(held), _ => { });
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await delivered.Task.WaitAsync(_wait, Token);
        await harness.EndInputAsync();
        try
        {
            await writing.Task.WaitAsync(_wait, Token);
            if (stopVault)
            {
                app.Dispose();
            }

            Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        }
        finally
        {
            resume.TrySetResult();
        }

        Assert.Equal(UnlockWaitEnd.Cancelled, await ended.Task.WaitAsync(_wait, Token));
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Equal(["cancelled"], log.Lines().Select(line => Text(line, "method")));
        Assert.Empty(harness.AuditLines());
    }

    [Theory]
    [InlineData(9)]
    [InlineData(11)]
    public async Task APausedBridge_CanStillConfirmARefusalBeforeCancelling(int secondsPaused)
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        var clock = new ManualClock();
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var delivered = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, held => delivered.TrySetResult(held), _ => { });
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        var row = await delivered.Task.WaitAsync(_wait, Token);
        waiting.Refuse(row.Token);
        clock.Advance(TimeSpan.FromSeconds(secondsPaused));
        await harness.EndInputAsync();
        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.Equal(["cancelled"], log.Lines().Select(line => Text(line, "method")));
        Assert.Empty(harness.AuditLines());
    }

    [Theory]
    [InlineData(AuditTools.Credential)]
    [InlineData(_attachment)]
    [InlineData(AuditTools.List)]
    [InlineData(AuditTools.Find)]
    [InlineData(AuditTools.Set)]
    [InlineData(AuditTools.Value)]
    [InlineData(AuditTools.Save)]
    [InlineData(AuditTools.Run)]
    [InlineData(AuditTools.ItemChange)]
    public async Task ACancelledWaitTheAppCannotWrite_IsRecordedOnceByTheBridge(string tool)
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => null);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, _ => delivered.TrySetResult(), _ => { });
        const string sentinel = "SYNTHETIC-VALUE-456";
        var args = Arguments(tool, harness);
        if (tool == AuditTools.Save)
        {
            args["value"] = sentinel;
        }

        var asking = client.CallToolAsync(ToolFor(tool), args, cancellationToken: Token).AsTask();
        await delivered.Task.WaitAsync(_wait, Token);
        await harness.EndInputAsync();
        var result = await asking.WaitAsync(_wait, Token);
        Assert.True(result.IsError);
        Assert.DoesNotContain(sentinel, TextOf(result), StringComparison.Ordinal);
        Assert.Empty(waiting.Waiting);
        clock.Advance(WaitingToUnlock.Expiry);
        Assert.DoesNotContain(sentinel, harness.AuditText, StringComparison.Ordinal);
        Assert.Equal([("failed", "denied")], harness.AuditLines().Select(line => (Text(Line(line), "method"), Text(Line(line), "decision"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConfirmedWriter_KeepsTheWaitAcrossLostReplies(bool loseTwoFollowups)
    {
        await using var harness = WithNobodyHoldingTheVault();
        harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        var vault = VaultIdentity.Of(home, harness.VaultPath);
        var clock = new ManualClock();
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        log.Log.AppendFinished += _ =>
        {
            writing.TrySetResult();
            if (!resume.Task.Wait(_wait))
            {
                throw new TimeoutException("Did not release the app writer.");
            }
        };

        var receipts = ApproverEndpoint.LockedAppPrefix + "r-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(7));
        var withdrawals = 0;
        string? firstState = null;
        JsonObject Answer(JsonObject request)
        {
            var reply = LockedAppEndpoint.Answer(request, vault, waiting);
            switch (EndpointLines.Text(request, "kind"))
            {
                case "wait":
                    reply["receipts"] = receipts;
                    break;
                case "cancel-wait":
                    var attempt = Interlocked.Increment(ref withdrawals);
                    if (attempt == 1)
                    {
                        firstState = EndpointLines.Text(reply, "state");
                    }
                    else if (loseTwoFollowups && attempt <= 5)
                    {
                        // Two lost follow-ups, each on the receipt pipe then its fallback, after a confirmed pending answer.
                        throw new IOException("dropped on purpose");
                    }

                    break;
            }

            return reply;
        }

        KnockListener Listener(string name) => new(name, (pipe, stop) => EndpointLines.AnswerAsync(pipe, Answer, TimeSpan.FromSeconds(1), TimeProvider.System, stop), _ => { });
        using var app = Listener(harness.LockedAppName!);
        using var endpoint = Listener(receipts);
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1, _wait, "request never held");
        var expiring = Task.Run(() => clock.Advance(WaitingToUnlock.Expiry), Token);
        CallToolResult result;
        try
        {
            await writing.Task.WaitAsync(_wait, Token);
            await harness.EndInputAsync();
            result = await asking.WaitAsync(_wait, Token);
        }
        finally
        {
            resume.TrySetResult();
            await expiring.WaitAsync(_wait, Token);
        }

        Assert.Equal(nameof(UnlockWaitState.Waiting), firstState);
        Assert.True(withdrawals >= 5);
        Assert.True(result.IsError);
        Assert.Equal(["timed-out"], log.Lines().Select(line => Text(line, "method")));
        Assert.Empty(harness.AuditLines());
        Assert.Equal(ToolText.AuditPending, TextOf(result));
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(11, true)]
    [InlineData(11, false)]
    public async Task APausedBridge_CanStillConfirmAnExpiredWait(int secondsAfterTimeout, bool cancel)
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        var clock = new ManualClock();
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var delivered = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, held => delivered.TrySetResult(held), _ => { });
        var asking = client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask();
        await delivered.Task.WaitAsync(_wait, Token);
        clock.Advance(WaitingToUnlock.Expiry);
        clock.Advance(TimeSpan.FromSeconds(secondsAfterTimeout));
        if (cancel)
        {
            await harness.EndInputAsync();
        }

        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
        Assert.Equal(["timed-out"], log.Lines().Select(line => Text(line, "method")));
        Assert.Empty(harness.AuditLines());
    }

    [Fact]
    public async Task AnOwnerThatAnswers_NeverTellsTheLockedApp()
    {
        await using var approver = new FakeApprover();
        approver.Start();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var client = await harness.StartAsync();
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);

        var results = await AskEveryWayAsync(client, harness);

        Assert.Single(approver.Received);
        Assert.Equal(1, approver.Runs);
        Assert.DoesNotContain(results, result => TextOf(result).Contains("keypaste app is open", StringComparison.Ordinal));

        Assert.Equal(0, await RowsBeforeOursAsync(harness.LockedAppName!, waiting));
    }

    [Fact]
    public async Task AnAppLockedOnAnotherVault_IsNotTold_AndTheRefusalIsTodays()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var another = LockedAppEndpoint.NameFor(VaultIdentity.Of(
            Path.GetDirectoryName(harness.AuditPath)!,
            Path.Combine(Path.GetDirectoryName(harness.VaultPath)!, "other.kdbx")));
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(another, harness, waiting, TimeProvider.System);

        var results = await AskEveryWayAsync(client, harness);

        Assert.NotEqual(harness.LockedAppName, another);
        Assert.Equal([ToolText.NoApprover, ToolText.NoApprover, ToolText.NoApprover], results.Select(TextOf));

        Assert.Equal(0, await RowsBeforeOursAsync(another, waiting));
    }

    [Fact]
    public async Task ASocketAnEndedAppLeft_IsNoLockedApp_SoTheRefusalSaysKeypasteIsClosed()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        using var left = new LeftSocket(harness.LockedAppName!);

        var results = await AskEveryWayAsync(client, harness);

        Assert.Equal([ToolText.NoApprover, ToolText.NoApprover, ToolText.NoApprover], results.Select(TextOf));
        Assert.True(left.IsThere, "a request took the file the ended app left");
    }

    private static async Task SendWaitsAsync(McpHarness harness, HarnessChannels channels, int count, Func<int> delivered)
    {
        await InitializeAsync(channels);
        string[] tools = [AuditTools.Credential, AuditTools.Save, AuditTools.ItemChange];
        for (var i = 0; i < count; i++)
        {
            var name = tools[i];
            await SendAsync(channels, new { jsonrpc = "2.0", id = 11 + i, method = "tools/call", @params = new { name = ToolFor(name), arguments = Arguments(name, harness) } });
            var expected = i + 1;
            await Eventually.HoldsAsync(() => delivered() == expected, _wait, "the request did not reach the app");
        }
    }

    [Theory]
    [InlineData(2, true, false, false)]
    [InlineData(2, true, true, false)]
    [InlineData(2, false, true, false)]
    [InlineData(3, false, true, false)]
    [InlineData(3, true, true, false)]
    [InlineData(2, true, true, true)]
    public async Task ConcurrentWithdrawals_ConfirmEachWriteEvenWhenOneIsSlow(int count, bool stopOriginal, bool slowFirst, bool failSecond)
    {
        // A status poll after the listener stops would release the wait before cancellation reaches it.
        var clock = new ManualClock();
        await using var harness = WithNobodyHoldingTheVault(stopOriginal ? clock : null);
        if (slowFirst)
        {
            harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        }

        var channels = harness.Serve();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "owner"));
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var waiting = new WaitingToUnlock(clock, () => Interlocked.Increment(ref attempts) == 2 && failSecond ? null : log.Log);
        var starts = 0;
        var ends = 0;
        waiting.Ended += (_, _) => Interlocked.Increment(ref ends);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath),
            waiting, _ => Interlocked.Increment(ref starts), _ => { });
        log.Log.AppendFinished += _ =>
        {
            if (writing.TrySetResult() && slowFirst && !resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The first test writer never resumed.");
            }
        };
        await SendWaitsAsync(harness, channels, count, () => Volatile.Read(ref starts));

        if (stopOriginal)
        {
            app.Dispose();
        }

        try
        {
            for (var i = 0; i < count; i++)
            {
                await SendAsync(channels, new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 11 + i } });
                if (i == 0)
                {
                    await writing.Task.WaitAsync(_wait, Token);
                }
            }

            await Eventually.HoldsAsync(() => harness.CallsEnded == count, _wait, "the cancelled calls did not finish");
            if (slowFirst)
            {
                // The first append holds its own completion. Every other request must already have an answer.
                Assert.Equal(count - 1, Volatile.Read(ref ends));
            }

            Assert.Equal(failSecond ? new[] { "failed" } : [], harness.AuditLines().Select(line => Text(Line(line), "method")));
        }
        finally
        {
            resume.TrySetResult();
        }

        await Eventually.HoldsAsync(() => Volatile.Read(ref ends) == count, _wait, "missing wait completion");
        clock.Advance(WaitingToUnlock.Expiry);
        // Two writes at one moment make one of them try again, so only the lines are counted exactly.
        Assert.InRange(Volatile.Read(ref attempts), count, int.MaxValue);
        Assert.Equal(Enumerable.Repeat("cancelled", failSecond ? count - 1 : count), log.Lines().Select(line => Text(line, "method")));
        Assert.Empty(waiting.Waiting);
    }

    [Theory]
    [InlineData(AuditTools.List, false)]
    [InlineData(AuditTools.Find, true)]
    public async Task ACancelledLookupAcrossLockedVaults_HasOneRecordPerVault(string tool, bool failWrite)
    {
        await using var harness = McpHarness.OfVaults("North", "East", "West");
        var channels = harness.Serve();
        var clock = new ManualClock();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "owner"));
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var other = new WaitingToUnlock(clock, () => failWrite ? null : log.Log);
        using var north = ListenFor(harness, "North", waiting, TimeProvider.System);
        using var east = ListenFor(harness, "East", other, TimeProvider.System);
        using var west = ListenFor(harness, "West", waiting, TimeProvider.System);
        await InitializeAsync(channels);
        await SendAsync(channels, new { jsonrpc = "2.0", id = 32, method = "tools/call", @params = new { name = ToolFor(tool), arguments = Arguments(tool, harness) } });
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 2 && other.Waiting.Count == 1, _wait, "did not admit all three waits");
        var expected = waiting.Waiting.Concat(other.Waiting).Select(row => row.VaultKey).Order().ToList();
        await SendAsync(channels, new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 32 } });
        await Eventually.HoldsAsync(() => harness.CallsEnded == 1, _wait, "the cancelled call did not finish");
        Assert.Empty(waiting.Waiting);
        Assert.Empty(other.Waiting);
        clock.Advance(WaitingToUnlock.Expiry);
        var lines = log.Lines();
        var bridge = harness.AuditLines().Select(Line).ToArray();
        Assert.Equal(expected, lines.Concat(bridge).Select(row => Text(row, "vault")).Order());
        Assert.All(lines, row => Assert.Equal(("cancelled", "denied", AuditTools.WaitForUnlock),
            (Text(row, "method"), Text(row, "decision"), Text(row, "tool"))));
        Assert.Equal(failWrite ? new[] { "failed" } : [], bridge.Select(row => Text(row, "method")));
    }

    /// <summary>
    /// Every request the app can hold, each through a bridge of its own, ends while the log is busy: no bridge's check goes unanswered long
    /// enough for it to record a refusal beside the app's.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFullListEndingWhileTheAuditFileIsBusy_IsRecordedOnceEach(bool locks)
    {
        var home = Directory.CreateTempSubdirectory("keypaste-full-list-").FullName;
        var vaultPath = Path.Combine(home, "vault.kdbx");
        var noOwner = "keypaste-unheld-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        List<McpHarness> bridges = [];
        using var log = new OwnerLog(Path.Combine(home, "owner"));
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var vault = VaultIdentity.Of(home, vaultPath);
        using var app = LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(vault), vault, waiting, _ => { }, _ => { });

        try
        {
            List<Task<CallToolResult>> asking = [];
            for (var i = 0; i < WaitingToUnlock.MostWaiting; i++)
            {
                bridges.Add(new McpHarness(noOwner, vaultPath) { SharedHome = home, Label = $"agent {i / WaitingToUnlock.MostPerRequester}" });
                var client = await bridges[i].StartAsync();
                asking.Add(client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask());
                await Eventually.HoldsAsync(() => waiting.Waiting.Count == i + 1, _wait, $"request {i} was never held");
            }

            using (var locked = AuditLog.AcquireWriteLock(log.Path))
            {
                Assert.NotNull(locked);
                var ending = Task.Run(() =>
                {
                    if (locks)
                    {
                        waiting.Lock();
                    }
                    else
                    {
                        clock.Advance(WaitingToUnlock.Expiry);
                    }
                }, Token);

                await Task.WhenAny([.. asking, Task.Delay(TimeSpan.FromSeconds(20), Token)]);
                Assert.Empty(bridges.SelectMany(bridge => bridge.AuditLines()).Select(line => Text(Line(line), "method")));
                Assert.DoesNotContain(asking, call => call.IsCompleted);
                Assert.Empty(log.Lines());
                await ending.WaitAsync(_wait, Token);
            }

            Assert.All(await Task.WhenAll(asking).WaitAsync(_wait, Token), result => Assert.True(result.IsError));
            Assert.Equal(Enumerable.Repeat(locks ? "vault-locked" : "timed-out", WaitingToUnlock.MostWaiting), log.Lines().Select(line => Text(line, "method")));
            Assert.Empty(bridges.SelectMany(bridge => bridge.AuditLines()));
        }
        finally
        {
            foreach (var bridge in bridges)
            {
                await bridge.DisposeAsync();
            }

            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>A quit whose log stays busy past its second writes no agent's line, so each bridge writes its own request's.</summary>
    [Fact]
    public async Task AQuitWithAFullListWhileTheAuditFileIsBusy_LeavesEachLineToItsBridge()
    {
        var home = Directory.CreateTempSubdirectory("keypaste-full-quit-").FullName;
        var vaultPath = Path.Combine(home, "vault.kdbx");
        var noOwner = "keypaste-unheld-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        List<McpHarness> bridges = [];
        using var log = new OwnerLog(Path.Combine(home, "owner"));
        var waiting = new WaitingToUnlock(new ManualClock(), () => log.Log);
        var vault = VaultIdentity.Of(home, vaultPath);
        using var app = LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(vault), vault, waiting, _ => { }, _ => { });

        try
        {
            List<Task<CallToolResult>> asking = [];
            for (var i = 0; i < WaitingToUnlock.MostWaiting; i++)
            {
                bridges.Add(new McpHarness(noOwner, vaultPath) { SharedHome = home, Label = $"agent {i / WaitingToUnlock.MostPerRequester}" });
                var client = await bridges[i].StartAsync();
                asking.Add(client.CallToolAsync(ToolText.AskToolName, Credential, cancellationToken: Token).AsTask());
                await Eventually.HoldsAsync(() => waiting.Waiting.Count == i + 1, _wait, $"request {i} was never held");
            }

            using (var locked = AuditLog.AcquireWriteLock(log.Path))
            {
                Assert.NotNull(locked);
                await Task.Run(waiting.Close, Token).WaitAsync(_wait, Token);
                app.Dispose();
                Assert.All(await Task.WhenAll(asking).WaitAsync(_wait, Token), result => Assert.True(result.IsError));
            }

            Assert.Empty(log.Lines());
            Assert.All(bridges, bridge => Assert.Equal("denied", Text(Line(Assert.Single(bridge.AuditLines())), "decision")));
        }
        finally
        {
            foreach (var bridge in bridges)
            {
                await bridge.DisposeAsync();
            }

            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>A tool set up without a name holds no more places by giving another name with each request, and its rows say the name each gave.</summary>
    [Fact]
    public async Task ANameThatChangesWithEachRequest_HoldsNoMorePlaces()
    {
        await using var harness = new McpHarness("keypaste-unheld-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))) { InItsOwnHome = true, Label = null };
        var channels = harness.Serve();
        WaitingToUnlock waiting = new(new ManualClock(), () => null);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);
        await InitializeAsync(channels);

        for (var i = 0; i < WaitingToUnlock.MostPerRequester; i++)
        {
            await AskAsync(i);
            var held = i + 1;
            await Eventually.HoldsAsync(() => waiting.Waiting.Count == held, _wait, $"request {i} was never held");
        }

        await AskAsync(WaitingToUnlock.MostPerRequester);
        await Eventually.HoldsAsync(() => harness.CallsEnded == 1 || waiting.Waiting.Count > WaitingToUnlock.MostPerRequester, _wait, "the request past the limit was neither held nor answered");
        Assert.Equal(["tool-0", "tool-1", "tool-2"], waiting.Waiting.Select(row => row.Requester));

        Task AskAsync(int i) => SendAsync(channels, new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 11 + i,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = ToolText.AskToolName,
                ["arguments"] = JsonSerializer.SerializeToNode(Credential),
                ["_meta"] = new JsonObject { [McpAudit.ClientInfoKey] = new JsonObject { ["name"] = $"tool-{i}", ["version"] = "1" } },
            },
        });
    }

    /// <summary>The file stays busy until every write has failed and every bridge has stopped asking, so only the app is left to write the lines.</summary>
    [Fact]
    public async Task ConcurrentWithdrawals_WhenTheAuditFileIsBusy_AreEachRecordedOnceItIsFree()
    {
        await using var harness = WithNobodyHoldingTheVault();
        harness.WithdrawalBound = LockedAppEndpoint.WithdrawalBound;
        var channels = harness.Serve();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "owner"));
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var starts = 0;
        var ends = 0;
        var failures = 0;
        waiting.Ended += (_, _) => Interlocked.Increment(ref ends);
        log.Log.AppendFinished += error =>
        {
            if (error is not null)
            {
                Interlocked.Increment(ref failures);
            }
        };
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath),
            waiting, _ => Interlocked.Increment(ref starts), _ => { });
        const int count = 3;
        await SendWaitsAsync(harness, channels, count, () => Volatile.Read(ref starts));

        using (var locked = AuditLog.AcquireWriteLock(log.Path))
        {
            Assert.NotNull(locked);
            for (var i = 0; i < count; i++)
            {
                await SendAsync(channels, new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 11 + i } });
            }

            await Eventually.HoldsAsync(() => harness.CallsEnded == count && Volatile.Read(ref failures) == count, _wait, "cancelled calls did not finish");
        }

        clock.Advance(WaitingToUnlock.Expiry);
        await Eventually.HoldsAsync(() => Volatile.Read(ref ends) == count, _wait, "missing wait completion");
        var appMethods = log.Lines().Select(line => "app/" + Text(line, "method")).ToArray();
        var bridgeMethods = harness.AuditLines().Select(line => "bridge/" + Text(Line(line), "method")).ToArray();
        var observed = string.Join(", ", appMethods.Concat(bridgeMethods));
        Assert.True(appMethods.Length + bridgeMethods.Length == count, $"Observed {failures} failed writes and records {observed}");
        Assert.All(appMethods, method => Assert.Equal("app/cancelled", method));
        Assert.Empty(bridgeMethods);
        Assert.Empty(waiting.Waiting);
    }
}
