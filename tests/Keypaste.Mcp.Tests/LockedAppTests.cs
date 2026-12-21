using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// A bridge whose agent finds the vault locked in the app waits on its unlock screen for up to 45 seconds (S-0008b): it goes on once
/// the vault opens, and is otherwise refused and recorded as before, told to ask again once it is unlocked; a listing waits for
/// nothing; a cancelled call ends at once; and no request makes a password prompt appear (THREATS.md T-7).
/// </summary>
[Trait("Level", "Integration")]
public sealed class LockedAppTests
{
    private const string _nobody = "the keypaste app does not have the vault unlocked";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Credential => new()
    {
        ["entry"] = "env/dev/STRIPE_KEY",
        ["field"] = "password",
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
    private static McpHarness WithNobodyHoldingTheVault() =>
        new("keypaste-unheld-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))) { InItsOwnHome = true };

    // A request for a value, a run and a listing, in that order.
    private static async Task<List<CallToolResult>> AskEveryWayAsync(McpClient client, McpHarness harness)
    {
        List<CallToolResult> results = [];

        results.Add(await client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token));
        results.Add(await client.CallToolAsync(ToolText.RunToolName, Run(harness), cancellationToken: Token));
        results.Add(await client.CallToolAsync(ToolText.ListToolName, cancellationToken: Token));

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

    [Fact]
    public async Task WithTheAppLockedOnThisVault_EachRequestAndAListingWaits_AndOnceItsTimeRunsOutIsRefusedSayingToAskAgain_InOneLineTheAppWrote()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync("--allow-run");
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
        Assert.Equal([ToolText.AppLocked, ToolText.AppLocked, ToolText.AppLockedForListing], results.Select(TextOf));
        Assert.Contains("ask again", ToolText.AppLocked, StringComparison.Ordinal);
        // What a row says is capped as a title is, so a long program path is cut short.
        Assert.Equal(["a value", Core.EntryNameSanitizer.SanitizeAskedForPerson("run " + Reporter.Path, WaitingToUnlock.LongestAsked).Text, "item names"], rows.Select(row => row.Asked));
        Assert.All(rows, row => Assert.Equal((UnlockWaitKind.Agent, McpHarness.ClientLabel), (row.Kind, row.Requester)));

        // The app's line for each wait is the call's one record; the bridge adds none (law 3).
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

        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();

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

        // The bridge adds no line: the owner answers an unlocked request, and the app writes the one for a wait that ran out (law 3).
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

    /// <summary>Answers as the app does but hangs up on the first reply to the selected kind of request.</summary>
    private sealed class LockedAppDroppingOneReply : IDisposable
    {
        private readonly KnockListener _listener;
        private int _dropped;
        private int _answeredAfterTheDrop;

        public LockedAppDroppingOneReply(string name, VaultIdentity vault, WaitingToUnlock waiting, string kind) =>
            _listener = new KnockListener(name, (pipe, stop) => EndpointLines.AnswerAsync(pipe, line => Answer(line, vault, waiting, kind), TimeSpan.FromSeconds(1), TimeProvider.System, stop), _ => { });

        public int AnsweredAfterTheDrop => Volatile.Read(ref _answeredAfterTheDrop);

        public void Dispose() => _listener.Dispose();

        private JsonObject Answer(JsonObject line, VaultIdentity vault, WaitingToUnlock waiting, string kind)
        {
            var reply = LockedAppEndpoint.Answer(line, vault, waiting);
            if (EndpointLines.Text(line, "kind") == kind)
            {
                // The answer's own way of giving up on a peer, so nothing is written back.
                if (Interlocked.Exchange(ref _dropped, 1) == 0)
                {
                    throw new IOException("dropped on purpose");
                }

                Interlocked.Increment(ref _answeredAfterTheDrop);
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

        var result = await client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token);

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
        var answered = await client.CallToolAsync(ToolText.ListToolName, cancellationToken: Token).AsTask().WaitAsync(_wait, Token);

        Assert.False(answered.IsError, TextOf(answered));
        Assert.Equal(["item names"], waiting.Waiting.Select(row => row.Asked));
        waiting.Lock();

        await harness.OwnerOf("Personal").DisposeAsync();
        var asking = client.CallToolAsync(ToolText.ListToolName, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 2, _wait, "the locked vaults never both waited on their unlock screens");
        Assert.False(asking.IsCompleted, "the listing ended while every vault it reaches waited");
        clock.Advance(WaitingToUnlock.Expiry);

        Assert.True((await asking.WaitAsync(_wait, Token)).IsError);
    }

    [Fact]
    public async Task ARequestThatWaits_GoesOnUnderTheUsualRules_OnceTheVaultIsUnlocked()
    {
        await using var approver = new FakeApprover();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var client = await harness.StartAsync("--allow-run");
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System);

        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => waiting.Waiting.Count == 1, _wait, "the request never waited on the unlock screen");
        Assert.Empty(approver.Received);

        approver.Start();
        waiting.Unlocked(harness.VaultPath);
        var result = await asking.WaitAsync(_wait, Token);

        Assert.Single(approver.Received);
        Assert.DoesNotContain("keypaste app is open", TextOf(result), StringComparison.Ordinal);
        Assert.Empty(waiting.Waiting);
    }

    [Fact]
    public async Task WithKeypasteClosed_ARequestStartsTheAppBesideTheBridgeOnce_WaitsOnItsUnlockScreen_AndGoesOnOnceUnlocked_S0008c()
    {
        await using var approver = new FakeApprover();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = new FakeAppStarter(() => Listen(harness.LockedAppName!, harness, waiting, TimeProvider.System));
        harness.ClosedApp = new ClosedApp(app, Path.GetDirectoryName(harness.AuditPath)!, TimeProvider.System);
        var client = await harness.StartAsync("--allow-run");

        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();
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

        var result = await client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token);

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

        var result = await client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.NoApprover, TextOf(result));
        Assert.Equal(0, app.Starts);
    }

    /// <remarks>The SDK's client never tells a server it gave up, so the notification a real client sends is written by hand, as <c>OneLinePerRequestTests</c> writes it.</remarks>
    [Theory]
    [InlineData(ToolText.CredentialToolName, false)]
    [InlineData(ToolText.SaveToolName, false)]
    [InlineData(ToolText.ValueToolName, false)]
    [InlineData(ToolText.ItemChangeToolName, false)]
    [InlineData(ToolText.CredentialToolName, true)]
    [InlineData(ToolText.AttachmentToolName, true)]
    [InlineData(ToolText.RunToolName, true)]
    [InlineData(ToolText.SetToolName, true)]
    [InlineData(ToolText.SaveToolName, true)]
    [InlineData(ToolText.ValueToolName, true)]
    [InlineData(ToolText.ItemChangeToolName, true)]
    [InlineData(ToolText.ListToolName, true)]
    [InlineData(ToolText.FindToolName, true)]
    public async Task ACallCancelledWhileItWaits_EndsAtOnce_WithOneRecord(string tool, bool reachable)
    {
        await using var harness = WithNobodyHoldingTheVault();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var starter = new FakeAppStarter(() => null);
        harness.ClosedApp = new ClosedApp(starter, home, TimeProvider.System);
        var channels = harness.Serve("--allow-run");
        var clock = new ManualClock();
        Assert.True(AuditLog.TryOpen(harness.AuditPath, TimeProvider.System, out var log, out var error), error);
        using var opened = log;
        var waiting = new WaitingToUnlock(clock, () => log);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = reachable
            ? LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, _ => delivered.SetResult(), _ => { })
            : null;
        using var reader = new StreamReader(channels.ClientReads, leaveOpen: true);

        async Task Send(object message)
        {
            await channels.ClientWrites.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(message), Token);
            await channels.ClientWrites.WriteAsync("\n"u8.ToArray(), Token);
            await channels.ClientWrites.FlushAsync(Token);
        }

        await Send(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = McpHarness.ClientName, version = McpHarness.ClientVersion } } });
        await reader.ReadLineAsync(Token);
        await Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
        var entry = "env/dev/STRIPE_KEY";
        var reason = "deploy the billing service to staging";
        object arguments = tool switch
        {
            ToolText.AttachmentToolName => new { entry, name = "certificate.pem", reason },
            ToolText.RunToolName => Run(harness),
            ToolText.SetToolName => new { items = new[] { new { entry, field = "password" }, new { entry = "env/dev/STRIPE_WEBHOOK", field = "password" } }, reason },
            ToolText.SaveToolName => new { item = entry, field = "password", reason },
            ToolText.ValueToolName => new { project = "acme", stage = "dev", variable = "STRIPE_KEY", reason },
            ToolText.ItemChangeToolName => new { entry, change = "mark_expired", reason },
            ToolText.ListToolName => new { },
            ToolText.FindToolName => new { text = "stripe" },
            _ => Credential,
        };
        await Send(new { jsonrpc = "2.0", id = 9, method = "tools/call", @params = new { name = tool, arguments } });

        if (reachable)
        {
            await delivered.Task.WaitAsync(_wait, Token);
            Assert.Single(waiting.Waiting);
        }
        else
        {
            await Eventually.HoldsAsync(() => starter.Starts == 1, _wait, "the bridge never tried to reach the app");
        }

        await Send(new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 9, reason = "the client gave up" } });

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
        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();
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

    [Fact]
    public async Task ClosingInputAfterAdmission_WithTheFirstCancellationReplyLost_LeavesOneAppRecord()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        using var app = new LockedAppDroppingOneReply(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, "cancel-wait");
        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();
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
    [InlineData("blocked-app", null, "failed")]
    [InlineData("expired-closed-log", null, "failed")]
    public async Task AWaitEndingAcrossUnlockOrShutdown_HasOneRecord(string transition, string? appMethod, string? bridgeMethod)
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync();
        var home = Path.GetDirectoryName(harness.AuditPath)!;
        using var log = new OwnerLog(Path.Combine(home, "app"));
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(harness.LockedAppName!, VaultIdentity.Of(home, harness.VaultPath), waiting, _ => delivered.SetResult(), _ => { });
        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();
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

        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();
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
        var asking = client.CallToolAsync(ToolText.CredentialToolName, Credential, cancellationToken: Token).AsTask();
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

    [Fact]
    public async Task AnOwnerThatAnswers_NeverTellsTheLockedApp()
    {
        await using var approver = new FakeApprover();
        approver.Start();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var client = await harness.StartAsync("--allow-run");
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
        var client = await harness.StartAsync("--allow-run");
        var another = LockedAppEndpoint.NameFor(VaultIdentity.Of(
            Path.GetDirectoryName(harness.AuditPath)!,
            Path.Combine(Path.GetDirectoryName(harness.VaultPath)!, "other.kdbx")));
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(another, harness, waiting, TimeProvider.System);

        var results = await AskEveryWayAsync(client, harness);

        Assert.NotEqual(harness.LockedAppName, another);
        Assert.Equal([ToolText.NoApprover, ToolText.NoApprover, ToolText.NoApproverForListing], results.Select(TextOf));

        Assert.Equal(0, await RowsBeforeOursAsync(another, waiting));
    }
}
