using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// Use separate logs to check which side records a completed call. A lost confirmation can cause a second entry (docs/audit-log.md).
/// </summary>
[Trait("Level", "Integration")]
public sealed class OneLinePerRequestTests : IAsyncLifetime
{
    private const string _master = "correct horse battery staple";
    private const string _sentinel = "SENTINEL-ONE-LINE-2d71c4";
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-one-line-").FullName;
    private readonly SessionLifetime _lifetime = new();
    private readonly Person _person = new();
    private Vault? _vault;
    private OwnerLog? _log;
    private ServedOwner? _owner;
    private volatile bool _unwritable;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string Home => Path.Combine(_directory, "home");

    private string Pipe { get; } = "keypaste-one-line-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public ValueTask InitializeAsync()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        _vault.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "STRIPE_KEY", Password = _sentinel });
        _vault.Save();
        _log = new OwnerLog(Home);

        _owner = ServedOwner.Listen(
            new SessionServerOptions
            {
                Vault = VaultIdentity.Of(Home, VaultPath),
                Lifetime = _lifetime,
                CurrentLifetime = () => _lifetime,
                UnlockedFor = asked => ReferenceEquals(asked, _lifetime) && asked.IsLive ? _vault : null,
                Channel = _person,
                Rules = TestSession.Settings(),
                Audit = () => _unwritable ? null : _log?.Log,

                // Set so this owner serves saves and item changes; no test here lets one be written.
                WriteEdit = (_, _) => new AgentSave(AgentSaveOutcome.Locked, "nothing is written in these tests"),
            },
            Pipe);

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.End();

        if (_owner is not null)
        {
            await _owner.DisposeAsync();
        }

        _lifetime.Dispose();
        _log?.Dispose();
        _vault?.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static Dictionary<string, object?> Ask() => new()
    {
        ["ids"] = new[] { "env/dev/STRIPE_KEY#password" },
        ["reason"] = "deploy the billing service to staging",
    };

    /// <summary>The ID belongs in the owner's log alone, even when the bridge runs in the same home after the vault closes.</summary>
    [Fact]
    public async Task The_owner_records_the_kept_vault_id_and_the_bridge_neither_answers_nor_logs_it()
    {
        var identity = VaultIdentity.Of(Home, VaultPath);
        var rules = new SealedAgentRules(AgentRulesFile.For(Home, identity), () => _vault, _lifetime.RulesWrite, edit => OwnersWrite.To(_vault!, edit));
        Assert.True(rules.TryChange(held => held with { Sentences = LinkedAccess.Read(_vault!, identity, held.Sentences).Sentences }, out var problem), problem);
        var id = Assert.IsType<string>(_lifetime.RulesWrite.KeptAccessId(identity.Key));
        _person.Answer = ApprovalAnswer.ApprovedOnce;

        await using (var open = new McpHarness(Pipe, VaultPath) { SharedHome = Home })
        {
            var client = await open.StartAsync("--expose", "env/**");
            Assert.NotEqual(true, (await client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token)).IsError);
            Assert.Contains(_sentinel, TextOf(await client.CallToolAsync(ToolText.AskToolName, Ask(), cancellationToken: Token)), StringComparison.Ordinal);
            Assert.DoesNotContain(id, open.Transcript, StringComparison.Ordinal);
            Assert.Empty(open.AuditLines());
            var lines = _log!.Lines().Where(line => line.GetProperty("tool").GetString() is AuditTools.List or AuditTools.Credential).ToList();
            Assert.Equal(2, lines.Count);
            Assert.All(lines, line =>
            {
                Assert.Equal(identity.Key, line.GetProperty("vault").GetString());
                Assert.Equal(id, line.GetProperty("vault_id").GetString());
            });
        }

        await _owner!.DisposeAsync();
        _owner = null;
        _vault!.Dispose();
        _vault = null;
        await using var closed = new McpHarness(Pipe, VaultPath) { SharedHome = Home };
        var bridge = await closed.StartAsync("--expose", "env/**");
        Assert.True((await bridge.CallToolAsync(ToolText.AskToolName, Ask(), cancellationToken: Token)).IsError);
        Assert.DoesNotContain(id, closed.Transcript, StringComparison.Ordinal);
        var refusal = JsonElement.Parse(Assert.Single(closed.AuditLines()));
        Assert.Equal("no-approver", refusal.GetProperty("method").GetString());
        Assert.Equal(identity.Key, refusal.GetProperty("vault").GetString());
        Assert.False(refusal.TryGetProperty("vault_id", out _));
    }

    /// <summary>
    /// An answered call is the owner's line, in the owner's home, though the bridge was told to log
    /// somewhere else: no bridge argument moves it.
    /// </summary>
    [Fact]
    public async Task AnAnsweredCall_IsOneLineInTheOwnersLog_WhereverTheBridgeLogs()
    {
        _person.Answer = ApprovalAnswer.ApprovedOnce;
        await using var harness = new McpHarness(Pipe, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var listing = await client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token);
        var released = await client.CallToolAsync(ToolText.AskToolName, Ask(), cancellationToken: Token);

        Assert.NotEqual(true, listing.IsError);
        Assert.Contains(_sentinel, TextOf(released), StringComparison.Ordinal);
        Assert.NotEqual(Path.GetDirectoryName(harness.AuditPath), Home);
        Assert.Empty(harness.AuditLines());

        var lines = _log!.Lines();
        Assert.Equal(["list_entry_names", "request_credential"], lines.Select(line => line.GetProperty("tool").GetString()));
        Assert.All(lines, line =>
        {
            Assert.Equal("granted", line.GetProperty("decision").GetString());
            Assert.Equal("agent", line.GetProperty("actor").GetString());
            Assert.Equal(McpHarness.ClientName, line.GetProperty("client").GetProperty("name").GetString());
            Assert.Equal(McpHarness.ClientLabel, line.GetProperty("client").GetProperty("label").GetString());
            Assert.Equal(_lifetime.Id, line.GetProperty("session").GetString());
        });
        Assert.DoesNotContain(_sentinel, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A client that gives up while the person is being asked leaves one line, cancelled, and it is the
    /// owner's: the bridge withdrew the request it had sent, and the owner recorded the withdrawal.
    /// </summary>
    [Fact]
    public async Task AClientThatGivesUpWhileAsked_IsOneCancelledLine_TheOwners()
    {
        _person.Hold = true;
        await using var harness = new McpHarness(Pipe, VaultPath);
        await GiveUpWhileAskedAsync(harness, ToolText.AskToolName, Ask());

        var line = Assert.Single(_log!.Lines());
        Assert.Equal("request_credential", line.GetProperty("tool").GetString());
        Assert.Equal("cancelled", line.GetProperty("method").GetString());
        Assert.Equal(_lifetime.Id, line.GetProperty("session").GetString());
        Assert.True(_person.Withdrawn);
        Assert.Empty(harness.AuditLines());
        Assert.DoesNotContain(_sentinel, harness.Transcript, StringComparison.Ordinal);
    }

    /// <summary>
    /// A client that gives up on a save or an item change while the person is being asked leaves one line, cancelled, and it
    /// is the owner's, as a credential request's is: the bridge writes none of its own.
    /// </summary>
    [Theory]
    [InlineData(ToolText.SaveToolName)]
    [InlineData(ToolText.ChangeToolName)]
    public async Task AClientThatGivesUpOnAChangeWhileAsked_IsOneCancelledLine_TheOwners(string tool)
    {
        _person.Hold = true;
        await using var harness = new McpHarness(Pipe, VaultPath);
        await GiveUpWhileAskedAsync(harness, tool, ChangeAsked(tool));

        var line = Assert.Single(_log!.Lines());
        Assert.Equal(tool == ToolText.SaveToolName ? AuditTools.Save : AuditTools.ItemChange, line.GetProperty("tool").GetString());
        Assert.Equal("cancelled", line.GetProperty("method").GetString());
        Assert.Equal(_lifetime.Id, line.GetProperty("session").GetString());
        Assert.True(_person.Withdrawn);
        Assert.Empty(harness.AuditLines());
        Assert.DoesNotContain(_sentinel, harness.Transcript, StringComparison.Ordinal);
    }

    /// <summary>
    /// A client that gives up while asked, when the owner's log fails during the decision, leaves one
    /// line, the bridge's: the owner's answer to the withdrawn request says it was not recorded.
    /// </summary>
    [Fact]
    public async Task AClientThatGivesUpWhileAsked_IsOneLineInTheBridgesLog_WhenTheOwnersLogFailsMeanwhile()
    {
        _person.Hold = true;
        await using var harness = new McpHarness(Pipe, VaultPath);
        await GiveUpWhileAskedAsync(harness, ToolText.AskToolName, Ask(), whileAsked: () => _unwritable = true);

        var line = Assert.Single(harness.AuditLines());
        Assert.Equal("request_credential", Field(line, "tool"));
        Assert.Equal("agent", Field(line, "actor"));
        Assert.Equal("denied", Field(line, "decision"));
        Assert.True(_person.Withdrawn);
        Assert.Empty(_log!.Lines());
        Assert.DoesNotContain(_sentinel, harness.Transcript, StringComparison.Ordinal);
    }

    /// <summary>
    /// While the owner's log will not open, a call is refused before the person is asked, the agent is
    /// told it could not be recorded, and the bridge's line is its one line (THREATS.md T-6).
    /// </summary>
    [Fact]
    public async Task ACallWhileTheOwnersLogWillNotOpen_IsRefusedUnasked_InOneBridgeLine()
    {
        _person.Answer = ApprovalAnswer.ApprovedOnce;
        _unwritable = true;
        await using var harness = new McpHarness(Pipe, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.AskToolName, Ask(), cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.AuditUnavailable, TextOf(result));
        Assert.False(_person.Asked.Task.IsCompleted);
        Assert.Equal("failed", Field(Assert.Single(harness.AuditLines()), "method"));
        Assert.Empty(_log!.Lines());
        Assert.DoesNotContain(_sentinel, harness.Transcript, StringComparison.Ordinal);
    }

    /// <summary>A save of the credential's password, or a change that marks its item expired: each one the person is asked about.</summary>
    private static Dictionary<string, object?> ChangeAsked(string tool) => tool == ToolText.SaveToolName
        ? new() { ["item"] = "env/dev/STRIPE_KEY", ["field"] = "password", ["reason"] = "store the rotated billing key" }
        : new() { ["id"] = "env/dev/STRIPE_KEY", ["do"] = "expire", ["reason"] = "the billing key was rotated" };

    /// <summary>Calls <paramref name="tool"/> through the shipped bridge, withdraws the call once the person is being asked, and waits for the bridge to finish it.</summary>
    /// <remarks>
    /// The SDK's client never tells a server it gave up, so the notification a real client sends is
    /// written by hand here, as <c>RunToolTests.ClientCancel_KillsTheChild</c> writes it.
    /// </remarks>
    private async Task GiveUpWhileAskedAsync(McpHarness harness, string tool, Dictionary<string, object?> arguments, Action? whileAsked = null)
    {
        var channels = harness.Serve("--expose", "env/**");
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
        await Send(new { jsonrpc = "2.0", id = 9, method = "tools/call", @params = new { name = tool, arguments } });

        await _person.Asked.Task.WaitAsync(_wait, Token);
        whileAsked?.Invoke();
        await Send(new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 9, reason = "the client gave up" } });
        await Eventually.HoldsAsync(() => harness.CallsEnded == 1, _wait, "the bridge never finished the withdrawn call");
    }

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static string? Field(string line, string name)
    {
        using var parsed = JsonDocument.Parse(line);
        return parsed.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    /// <summary>The person: answers as told, or holds any prompt up until it is withdrawn; never enters a value to save.</summary>
    private sealed class Person : IApprovalChannel
    {
        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        internal bool Hold { get; set; }

        internal bool Withdrawn { get; private set; }

        internal TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => new(await AnswerAsync(cancellationToken));

        private async ValueTask<ApprovalAnswer> AnswerAsync(CancellationToken cancellationToken)
        {
            Asked.TrySetResult();

            if (!Hold)
            {
                return Answer;
            }

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Withdrawn = true;
            }

            return ApprovalAnswer.Denied;
        }
    }
}
