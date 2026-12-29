using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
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

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-hand-over-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static Task<CallToolResult> AskAsync(McpClient client) =>
        client.CallToolAsync(ToolText.AskToolName, new Dictionary<string, object?> { ["ids"] = new[] { "env/dev/STRIPE_KEY#password" }, ["reason"] = "deploy" }, cancellationToken: Token).AsTask();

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
        var path = Path.Combine(_directory, "vault.kdbx");
        using var log = new OwnerLog(Path.Combine(_directory, "home"));
        using var vault = ClaimedVault.Create(path, "correct horse battery staple");
        vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "STRIPE_KEY", Password = _password });
        vault.Save();
        using var lifetime = new SessionLifetime();
        using var gate = new ApprovalGate(new Allowing(), TimeProvider.System, ApprovalLimits.Default);
        var authority = new SessionAuthority(
            VaultIdentity.Of(KeypasteHome.Resolve(null), path),
            () => lifetime,
            ServedOwner.VaultHandler(() => vault, gate, IAgentRules.Of(TestSession.Sees)),
            audit: () => log.Log,
            new SessionEnvironments(gate, _ => vault, TimeProvider.System));
        await using var owner = ServedOwner.Serve(authority, answering: new EndingFirst(authority, reload ? lifetime.Withdraw : lifetime.End));
        await using var harness = new McpHarness(owner.PipeName, path);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await AskAsync(client);

        Assert.Equal((true, reload ? ToolText.VaultChanged : ToolText.VaultLocked), (result.IsError, TextOf(result)));
        Assert.DoesNotContain(_password, harness.Transcript, StringComparison.Ordinal);
        var lines = log.Lines().Where(line => line.GetProperty("tool").GetString() == AuditTools.Credential).ToList();
        Assert.Equal(["granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Single(lines.Select(line => line.GetProperty("request").GetString()).Distinct());
        Assert.Contains("before the agent was given this", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Empty(harness.AuditLines());
        Assert.Empty(authority.Released);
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

        public ValueTask<HandOverReply> HandOverAsync(HandOverRequest request, string connectionId, CancellationToken cancellationToken)
        {
            end();
            return inner.HandOverAsync(request, connectionId, cancellationToken);
        }

        public void Disconnected(string connectionId) => inner.Disconnected(connectionId);
    }
}
