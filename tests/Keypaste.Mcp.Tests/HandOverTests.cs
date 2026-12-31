using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static Keypaste.Mcp.Tests.Answers;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// The bridge holds a value it was sent and asks the owner again as it is about to write it: only a yes gives it to the agent, and
/// nothing the bridge writes holds it otherwise.
/// </summary>
[Trait("Level", "Integration")]
public sealed class HandOverTests : IDisposable
{
    private const string _password = "SENTINEL-HAND-OVER-93c1";
    private const string _username = "SENTINEL-HAND-OVER-USER-5e2b";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-hand-over-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static Task<CallToolResult> AskAsync(McpClient client, params string[] ids) =>
        client.CallToolAsync(ToolText.AskToolName, new Dictionary<string, object?> { ["ids"] = ids.Length > 0 ? ids : ["env/dev/STRIPE_KEY#password"], ["reason"] = "deploy" }, cancellationToken: Token).AsTask();

    [Fact]
    public async Task A_value_the_owner_still_allows_reaches_the_agent_and_is_asked_about_once()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        var result = await AskAsync(client);

        Assert.False(result.IsError);
        Assert.Contains(FakeApprover.Sentinel, TextOf(result), StringComparison.Ordinal);
        Assert.Equal(FakeApprover.ReleaseId, Assert.Single(harness.Approver.HandedOver).Id);
        Assert.Empty(harness.AuditLines());
    }

    /// <summary>An owner that recorded why keeps the only line; for one that didn't, or that never answers, the bridge writes it.</summary>
    [Theory]
    [InlineData("recorded", 0)]
    [InlineData("unrecorded", 1)]
    [InlineData("gone", 1)]
    [InlineData("silent", 1)]
    public async Task Without_a_yes_the_agent_gets_a_refusal_and_never_the_value(string answer, int lines)
    {
        await using var harness = new McpHarness();
        harness.Approver.HandingOver = async waiting =>
        {
            if (answer == "silent")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, waiting);
            }

            return answer == "gone"
                ? throw new IOException("the app went away")
                : new HandOverReply(false, AuditMethod.VaultLocked, "the vault was locked before the agent was given this", answer == "recorded");
        };
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        var result = await AskAsync(client);

        Assert.True(result.IsError);
        Assert.Equal(answer is "silent" or "gone" ? ToolText.NoSession : ToolText.VaultLocked, TextOf(result));
        Assert.DoesNotContain(FakeApprover.Sentinel, harness.Transcript, StringComparison.Ordinal);
        Assert.Equal(lines, harness.AuditLines().Length);
        Assert.All(harness.AuditLines(), line => Assert.Contains("\"decision\":\"denied\"", line, StringComparison.Ordinal));
        Assert.DoesNotContain(FakeApprover.Sentinel, harness.AuditText, StringComparison.Ordinal);
    }

    /// <summary>An answer the library never writes is let go: it is recorded as not given, and its lane comes back.</summary>
    [Fact]
    public async Task An_answer_never_written_is_recorded_as_not_given_and_gives_its_lane_back()
    {
        var (asked, freed, settled) = (0, 0, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        var handOver = new HandOver(
            _ =>
            {
                asked++;
                return ValueTask.FromResult<HandOverReply?>(new HandOverReply(true, AuditMethod.Answered, string.Empty, true));
            },
            _ =>
            {
                freed++;
                return ValueTask.CompletedTask;
            });
        var handOvers = new HandOvers(TimeProvider.System);
        using var call = new CancellationTokenSource();
        var id = new RequestId(7);

        var queued = await handOvers.HoldAsync(id, handOver, Settle, call.Token);
        await call.CancelAsync();

        Assert.True(queued.IsError);
        Assert.False(await settled.Task.WaitAsync(TimeSpan.FromSeconds(10), Token));
        Assert.Equal((0, 1), (asked, freed));
        Assert.Null(await handOvers.TakeAsync(id));

        async Task<CallToolResult> Settle(CancellationToken cancelled)
        {
            settled.TrySetResult(await handOver.AskAsync(cancelled) is { Allowed: true });
            return ToolResults.Done;
        }
    }

    /// <summary>A project's key whose reply says it was released and holds no value gives nothing, and never uses up the bridge's lanes.</summary>
    [Fact]
    public async Task A_released_key_with_no_value_gives_nothing_and_gives_its_lane_back()
    {
        await using var harness = new McpHarness();
        harness.Approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/acme", "dev").WithId(), ["STRIPE_KEY"], ["env:acme:dev"])], string.Empty, true);
        harness.Approver.ValueAnswer = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "released") { Outcome = ValueOutcome.Released };
        harness.Approver.Start();
        var client = await harness.StartAsync();

        for (var call = 0; call <= ApproverConnection.Lanes; call++)
        {
            var result = await client.CallToolAsync(ToolText.AskToolName, new Dictionary<string, object?> { ["ids"] = new[] { "kp://acme/dev/STRIPE_KEY" }, ["reason"] = "deploy" }, cancellationToken: Token);

            Assert.True(result.IsError);
            Assert.NotEqual(ToolText.Busy, TextOf(result));
        }

        Assert.Equal(ApproverConnection.Lanes + 1, harness.Approver.ValuesReceived.Count);
    }

    /// <summary>An app from before this check is asked for no value, so nobody is asked and the agent is told which side to update.</summary>
    [Fact]
    public async Task An_app_that_cannot_be_asked_again_is_asked_for_nothing()
    {
        await using var harness = new McpHarness();
        harness.Approver.HandsOver = false;
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        var result = await AskAsync(client);

        Assert.Equal((true, ToolText.Older(OlderSide.App)), (result.IsError, TextOf(result)));
        Assert.Empty(harness.Approver.Received);
        Assert.Single(harness.AuditLines());
    }

    /// <summary>Without the owner's yes the command never starts, and the call isn't made again; an owner that recorded why keeps the only line.</summary>
    [Theory]
    [InlineData("recorded", 0)]
    [InlineData("unrecorded", 1)]
    [InlineData("gone", 1)]
    public async Task Without_a_yes_the_command_is_never_started(string answer, int lines)
    {
        await using var harness = new McpHarness();
        harness.Approver.RunAnswer = _ => FakeApprover.RunReplyOf(EnvOutcome.Resolved, AuditMethod.Prompt, [("DATABASE_URL", _password)]);
        harness.Approver.HandingOver = _ => answer == "gone"
            ? throw new IOException("the app went away")
            : ValueTask.FromResult(new HandOverReply(false, AuditMethod.VaultLocked, "the vault was locked before the agent was given this", answer == "recorded"));
        harness.Approver.Start();
        var client = await harness.StartAsync();
        var started = Path.Combine(_directory, "started");

        var result = await RunAsync(client, "--touch", started);

        Assert.False(File.Exists(started));
        Assert.Equal((true, answer == "gone" ? ToolText.NoSession : ToolText.VaultLocked), (result.IsError, TextOf(result)));
        Assert.Equal((1, 1), (harness.Approver.Runs, harness.Approver.HandedOver.Count));
        Assert.Equal(lines, harness.AuditLines().Length);
        Assert.All(harness.AuditLines(), line => Assert.Contains("\"decision\":\"denied\"", line, StringComparison.Ordinal));
        Assert.DoesNotContain(_password, harness.Transcript + harness.AuditText, StringComparison.Ordinal);
    }

    /// <summary>A run is asked for only where it can be asked about again, so 1.1.1's app is sent none and no card is put up.</summary>
    [Fact]
    public async Task An_app_that_can_be_asked_again_about_one_value_alone_is_sent_no_run()
    {
        await using var harness = new McpHarness();
        harness.Approver.HandsOverAll = false;
        harness.Approver.RunAnswer = _ => FakeApprover.RunReplyOf(EnvOutcome.Resolved, AuditMethod.Prompt, [("DATABASE_URL", _password)]);
        harness.Approver.Start();
        var client = await harness.StartAsync();
        var started = Path.Combine(_directory, "started");

        var result = await RunAsync(client, "--touch", started);

        Assert.False(File.Exists(started));
        Assert.Equal((true, ToolText.Older(OlderSide.App)), (result.IsError, TextOf(result)));
        Assert.Equal(0, harness.Approver.Runs);
        Assert.Single(harness.AuditLines());
    }

    private Task<CallToolResult> RunAsync(McpClient client, params string[] steps) =>
        client.CallToolAsync(
            ToolText.RunToolName,
            new Dictionary<string, object?> { ["command"] = new[] { Reporter.Path }.Concat(steps).ToArray(), ["directory"] = _directory, ["project"] = "acme-api", ["reason"] = "migrate" },
            cancellationToken: Token).AsTask();

    /// <summary>1.1.1 answers about a value given alone and about no other, so it is asked for no set, and still for one value.</summary>
    [Fact]
    public async Task An_app_that_can_be_asked_again_about_one_value_alone_is_asked_for_no_set()
    {
        await using var harness = new McpHarness();
        harness.Approver.HandsOverAll = false;
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        var set = await AskAsync(client, "env/dev/STRIPE_KEY#password", "env/dev/STRIPE_KEY#username");

        Assert.Equal((true, ToolText.Older(OlderSide.App)), (set.IsError, TextOf(set)));
        Assert.Empty(harness.Approver.SetsReceived);
        Assert.Single(harness.AuditLines());
        Assert.Contains(FakeApprover.Sentinel, TextOf(await AskAsync(client)), StringComparison.Ordinal);
    }

    /// <summary>Each value keeps its own lane until it is given, so as many as the bridge carries at once are all given, and their lanes come back.</summary>
    [Fact]
    public async Task Values_asked_for_at_once_are_each_given_and_their_lanes_come_back()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        for (var round = 0; round < 3; round++)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, ApproverConnection.Lanes).Select(_ => AskAsync(client)));

            Assert.All(results, result => Assert.Contains(FakeApprover.Sentinel, TextOf(result), StringComparison.Ordinal));
        }

        Assert.Equal(3 * ApproverConnection.Lanes, harness.Approver.HandedOver.Count);
    }

    /// <summary>A real owner that locks once the bridge has the value: the bytes the agent reads never hold it, and one request's two lines say what happened.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lock_or_a_reload_once_the_bridge_has_the_value_stops_the_agent_getting_it(bool reload)
    {
        await using var served = Served(reload);
        await using var harness = new McpHarness(served.PipeName, served.VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await AskAsync(client);

        Assert.Equal((true, reload ? ToolText.VaultChanged : ToolText.VaultLocked), (result.IsError, TextOf(result)));
        Assert.DoesNotContain(_password, harness.Transcript, StringComparison.Ordinal);
        var lines = served.Log.Lines().Where(line => line.GetProperty("tool").GetString() == AuditTools.Credential).ToList();
        Assert.Equal(["granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Single(lines.Select(line => line.GetProperty("request").GetString()).Distinct());
        Assert.Contains("before the agent was given this", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Empty(harness.AuditLines());
        Assert.Empty(served.Authority.Released);
    }

    /// <summary>The same for several values asked for together: none of them reaches the agent, and one line denies them all.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lock_or_a_reload_once_the_bridge_has_a_set_stops_the_agent_getting_any_of_it(bool reload)
    {
        await using var served = Served(reload);
        await using var harness = new McpHarness(served.PipeName, served.VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await AskAsync(client, "env/dev/STRIPE_KEY#password", "env/dev/STRIPE_KEY#username");

        Assert.Equal((true, reload ? ToolText.VaultChanged : ToolText.VaultLocked), (result.IsError, TextOf(result)));
        Assert.DoesNotContain(_password, harness.Transcript, StringComparison.Ordinal);
        Assert.DoesNotContain(_username, harness.Transcript, StringComparison.Ordinal);
        var lines = served.Log.Lines().Where(line => line.GetProperty("tool").GetString() == AuditTools.Set).ToList();
        Assert.Equal(["granted", "granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Single(lines.Select(line => line.GetProperty("request").GetString()).Distinct());
        Assert.Contains("before the agent was given this", lines[2].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Empty(harness.AuditLines());
        Assert.Empty(served.Authority.Released);
    }

    private ServedVault Served(bool reload) => new(_directory, reload);

    /// <summary>A real owner of a vault holding one login, which locks or reloads as its bridge asks again.</summary>
    private sealed class ServedVault : IAsyncDisposable
    {
        private readonly SessionLifetime _lifetime = new();
        private readonly Vault _vault;
        private readonly ApprovalGate _gate = new(new Allowing(), TimeProvider.System, ApprovalLimits.Default);
        private readonly ServedOwner _owner;

        internal ServedVault(string directory, bool reload)
        {
            VaultPath = Path.Combine(directory, "vault.kdbx");
            Log = new OwnerLog(Path.Combine(directory, "home"));
            _vault = ClaimedVault.Create(VaultPath, "correct horse battery staple");
            _vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "STRIPE_KEY", Username = _username, Password = _password });
            _vault.Save();
            Authority = new SessionAuthority(
                VaultIdentity.Of(KeypasteHome.Resolve(null), VaultPath),
                () => _lifetime,
                ServedOwner.VaultHandler(() => _vault, _gate, IAgentRules.Of(TestSession.Sees)),
                audit: () => Log.Log,
                new SessionEnvironments(_gate, _ => _vault, TimeProvider.System));
            _owner = ServedOwner.Serve(Authority, answering: new EndingFirst(Authority, reload ? _lifetime.Withdraw : _lifetime.End));
        }

        internal string VaultPath { get; }

        internal OwnerLog Log { get; }

        internal SessionAuthority Authority { get; }

        internal string PipeName => _owner.PipeName;

        public async ValueTask DisposeAsync()
        {
            await _owner.DisposeAsync();
            _lifetime.Dispose();
            _gate.Dispose();
            _vault.Dispose();
            Log.Dispose();
        }
    }

    private sealed class Allowing : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new CardAnswer(ApprovalAnswer.ApprovedOnce));
    }

    /// <summary>Ends the unlock as the bridge asks again, which is after it was sent the value.</summary>
    private sealed class EndingFirst(IApproverHandler inner, Action end) : IApproverHandler
    {
        public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken) =>
            inner.AttachAsync(request, connectionId, cancellationToken);

        public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken) =>
            inner.ListAsync(request, connectionId, cancellationToken);

        public ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken) =>
            inner.RequestAsync(request, connectionId, cancellationToken);

        public ValueTask<SetReply> RequestSetAsync(SetRequest request, string connectionId, CancellationToken cancellationToken) =>
            inner.RequestSetAsync(request, connectionId, cancellationToken);

        public ValueTask<HandOverReply> HandOverAsync(HandOverRequest request, string connectionId, CancellationToken cancellationToken)
        {
            end();
            return inner.HandOverAsync(request, connectionId, cancellationToken);
        }

        public void Disconnected(string connectionId) => inner.Disconnected(connectionId);
    }
}
