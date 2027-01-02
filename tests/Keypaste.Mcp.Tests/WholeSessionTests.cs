using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Requests;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static Keypaste.Mcp.Tests.Answers;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// One coding session from its first message to its last, through the plain connection and with no plugin: every obstacle an agent
/// meets on the way tells it how to go on, and no secret enters the conversation.
/// </summary>
[Trait("Level", "Integration")]
public sealed class WholeSessionTests : IDisposable
{
    private const string _databaseUrl = "SENTINEL-SESSION-URL-41c7";
    private const string _stripeKey = "SENTINEL-SESSION-KEY-41c7";
    private const string _refund = "refund the test payment";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-whole-session-").FullName;
    private readonly Person _person = new();
    private readonly FakeAgentRules _rules = new() { Rules = TestRules.Open };
    private readonly SessionLifetime _lifetime = new();
    private readonly ApprovalGate _gate;
    private readonly OwnerLog _log;
    private readonly Vault _vault;
    private readonly SessionAuthority _authority;

    public WholeSessionTests()
    {
        _vault = ClaimedVault.Create(VaultPath, "correct horse battery staple");
        ProjectVariables.Set(_vault, "acme-api", "DATABASE_URL", _databaseUrl);
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_person, TimeProvider.System, ApprovalLimits.Default) { KeepsUnanswered = true };
        _authority = new SessionAuthority(
            VaultIdentity.Of(KeypasteHome.Resolve(null), VaultPath),
            () => _lifetime,
            ServedOwner.VaultHandler(() => _vault, _gate, _rules),
            () => _log.Log,
            new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) ? _vault : null, TimeProvider.System),
            values: new SessionValues(_gate, (_, apply) => OwnersWrite.To(_vault, apply), narrate: null),
            saver: new SessionSaver(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) ? _vault : null, (_, apply) => OwnersWrite.To(_vault, apply), TimeProvider.System, narrate: null));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task An_agent_finds_a_missing_key_has_it_typed_and_uses_it_without_ever_reading_it()
    {
        await using var owner = ServedOwner.Serve(_authority);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "**");

        // The agent learns to look here before it asks for a pasted key, within what every AI tool shows it.
        Assert.Contains("before asking the user to paste one", new string([.. (client.ServerInstructions ?? string.Empty).Take(512)]), StringComparison.Ordinal);

        // It finds the project, and that the key it needs isn't there.
        var overview = await CallAsync(client, "find", []);
        Assert.Equal("acme-api", Assert.Single(JsonOf(overview).GetProperty("projects").EnumerateArray()).GetProperty("name").GetString());
        var project = await CallAsync(client, "find", new() { ["project"] = "acme-api" });
        Assert.Equal(["DATABASE_URL"], Strings(Assert.Single(JsonOf(project).GetProperty("environments").EnumerateArray()), "keys"));

        // A mistyped name is answered with the one that was meant, and opens no card.
        var mistyped = await CallAsync(client, "ask", new() { ["ids"] = new[] { "kp://acme-api/dev/DATABASE_URI" }, ["reason"] = "run the migration" });
        Assert.Contains("DATABASE_URL", TextOf(mistyped), StringComparison.Ordinal);
        Assert.Equal(0, _person.Asked);

        // The person types the missing key into keypaste, and the agent learns that it was saved and what to call it.
        _person.Answer = ApprovalAnswer.ApprovedOnce;
        var typed = JsonOf(await CallAsync(client, "ask", new() { ["ids"] = new[] { "kp://acme-api/dev/STRIPE_KEY" }, ["reason"] = "take a test payment" }));
        Assert.Equal("saved", typed.GetProperty("status").GetString());
        var id = typed.GetProperty("id").GetString()!;

        // With commands set to Never, the answer is the one refusal.
        _rules.Rules = TestRules.Open.Saying(AccessActions.Commands, AccessRule.Block);
        var off = await RunAsync(client, id, "--stdout", "STRIPE_KEY");
        Assert.Equal(NothingGiven.Reason, TextOf(off));
        _rules.Rules = TestRules.Open;

        // A line break is named with the way around it, and nobody is asked about a command they can't be shown.
        var asked = _person.Asked;
        var broken = await RunAsync(client, id, "--print", "first\nsecond");
        Assert.Contains("holds a line break", TextOf(broken), StringComparison.Ordinal);
        Assert.Contains("put that text in a file", TextOf(broken), StringComparison.Ordinal);
        Assert.Equal(asked, _person.Asked);

        // The id the save gave works as it is, and the command gets the value while the conversation gets its name.
        var ran = await RunAsync(client, id, "--stdout", "STRIPE_KEY");
        Assert.False(ran.IsError, TextOf(ran));
        Assert.Equal(0, JsonOf(ran).GetProperty("exit").GetInt32());
        Assert.Equal("STRIPE_KEY=[keypaste:STRIPE_KEY]", StdoutOf(ran).Trim());

        // The same call again is a new request, which is asked about and then runs.
        asked = _person.Asked;
        Assert.Equal(0, JsonOf(await RunAsync(client, id, "--stdout", "STRIPE_KEY")).GetProperty("exit").GetInt32());
        Assert.Equal(asked + 1, _person.Asked);

        // It asks without waiting, looks something up meanwhile, and comes back for the command, which runs only then.
        var card = _person.LeavesTheCardUp();
        var shown = _person.Asked;
        var told = await RunAsync(client, id, waits: false, _refund, "--stdout", "STRIPE_KEY");
        Assert.NotEqual(true, told.IsError);
        Assert.Equal(ToolText.Asked, TextOf(told));
        Assert.NotEqual(true, (await CallAsync(client, "find", new() { ["project"] = "acme-api" })).IsError);
        card.SetResult(ApprovalAnswer.ApprovedOnce);
        var collected = await RunAsync(client, id, waits: true, _refund, "--stdout", "STRIPE_KEY");
        Assert.False(collected.IsError, TextOf(collected));
        Assert.Equal("STRIPE_KEY=[keypaste:STRIPE_KEY]", StdoutOf(collected).Trim());
        Assert.Equal(shown + 1, _person.Asked);

        // A no is an answer the agent can go on from.
        _person.Answer = ApprovalAnswer.Denied;
        var denied = await CallAsync(client, "ask", new() { ["ids"] = new[] { "kp://acme-api/dev/DATABASE_URL" }, ["reason"] = "read the host" });
        Assert.NotEqual(true, denied.IsError);
        Assert.Equal(NothingGiven.Reason, TextOf(denied));

        foreach (var value in new[] { _databaseUrl, _stripeKey })
        {
            Assert.DoesNotContain(value, harness.Transcript, StringComparison.Ordinal);
            Assert.DoesNotContain(value, harness.AuditText, StringComparison.Ordinal);
            Assert.DoesNotContain(value, _log.Text(), StringComparison.Ordinal);
        }

        Assert.Equal(["granted", "granted", "granted", "granted"], Decisions(AuditTools.Value).Concat(Decisions(AuditTools.Run).Where(decision => decision == "granted")));
        Assert.Equal(["denied"], Decisions(AuditTools.Credential));
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        await client.CallToolAsync(tool, arguments, cancellationToken: Token);

    private Task<CallToolResult> RunAsync(McpClient client, string id, params string[] steps) => RunAsync(client, id, waits: true, "take a test payment", steps);

    private Task<CallToolResult> RunAsync(McpClient client, string id, bool waits, string reason, params string[] steps) => CallAsync(client, "run", new()
    {
        ["wait"] = waits,
        ["command"] = new[] { Reporter.Path }.Concat(steps).ToArray(),
        ["directory"] = _directory,
        ["env"] = new Dictionary<string, string> { ["STRIPE_KEY"] = id },
        ["reason"] = reason,
    });

    private IEnumerable<string?> Decisions(string tool) =>
        _log.Lines().Where(line => line.GetProperty("tool").GetString() == tool).Select(line => line.GetProperty("decision").GetString());

    /// <summary>The person at the app, who types the missing key.</summary>
    private sealed class Person : IApprovalChannel
    {
        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        internal int Asked { get; private set; }

        private TaskCompletionSource<ApprovalAnswer>? _card;

        /// <summary>Leaves the next card up until the test answers it.</summary>
        internal TaskCompletionSource<ApprovalAnswer> LeavesTheCardUp() => _card = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            new(await Answered()) { Value = _stripeKey };

        private ValueTask<ApprovalAnswer> Answered()
        {
            Asked++;
            return Interlocked.Exchange(ref _card, null) is { } card ? new ValueTask<ApprovalAnswer>(card.Task) : ValueTask.FromResult(Answer);
        }
    }
}
