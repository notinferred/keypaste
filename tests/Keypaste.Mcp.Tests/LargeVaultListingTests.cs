using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Ipc;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// A vault with more entries than one reply can carry, everything real except the human.
/// </summary>
/// <remarks>
/// <para>
/// A real KDBX vault, a real <see cref="VaultEntryNameLister"/>, a real
/// <see cref="ApproverHandler"/> behind a real <see cref="ApproverListener"/> on a real pipe, the
/// real bridge and a real MCP client — the same shape as <see cref="SecretHygieneTests"/>, in its
/// own class so that seeding two thousand entries does not slow that one's two dozen tests.
/// </para>
/// <para>
/// Two thousand entries is an unremarkable vault for anyone who has imported from a password
/// manager, and it is well over what one sixty-four kibibyte frame holds. Before a listing was bounded to one frame, that vault
/// could not be listed at all: the write threw, the connection went down, and it took with it the
/// grants scoped to it — so listing your own entries silently revoked an approval you had just
/// given. That is what <see cref="OnALargeVault_AConnectionSurvivesAListing"/> is about, and it is the
/// part a person would actually notice.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class LargeVaultListingTests : IAsyncLifetime
{
    private const string _master = "correct horse battery staple";
    private const string _sentinel = "SENTINEL-LARGE-VAULT-9a3e21";

    /// <summary>Comfortably past what one frame holds, and an ordinary size for a real vault.</summary>
    private const int _entries = 2000;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string _directory = string.Empty;
    private Vault? _vault;
    private OwnerLog? _log;
    private readonly ScriptedHuman _human = new();
    private RealOwner? _owner;

    private string PipeName { get; } =
        "keypaste-large-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public ValueTask InitializeAsync()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-large-").FullName;
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);

        _vault.AddEntry(new VaultEntry
        {
            GroupPath = "env/dev",
            Title = "STRIPE_KEY",
            Password = _sentinel,
        });

        for (var i = 0; i < _entries; i++)
        {
            _vault.AddEntry(new VaultEntry
            {
                GroupPath = "env/dev/services",
                Title = $"SERVICE_ACCOUNT_ACCESS_TOKEN_AB_{i:D4}",
                Username = "service",
                Password = $"not-the-sentinel-{i}",
            });
            _vault.AddTag(new EntryName("env/dev/services", $"SERVICE_ACCOUNT_ACCESS_TOKEN_AB_{i:D4}"), "env:services");
        }

        // What an agent is answered from is the vault as saved.
        _vault.Save();

        _log = new OwnerLog(Path.Combine(_directory, "home"));
        _owner = RealOwner.Start(_vault, _human, _log.Log, pipeName: PipeName);

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_owner is not null)
        {
            await _owner.DisposeAsync();
        }

        _vault?.Dispose();
        _log?.Dispose();

        Directory.Delete(_directory, recursive: true);
    }

    private static Dictionary<string, object?> Ask() =>
        new()
        {
            ["ids"] = new[] { "env/dev/STRIPE_KEY#password" },
            ["reason"] = "deploy the billing service to staging",
        };

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    /// <summary>The owner's methods, which record every request it answered; the bridge records none of them.</summary>
    private List<string> MethodsOf(McpHarness harness)
    {
        Assert.Empty(harness.AuditLines());

        return [.. _log!.Lines().Select(line => line.GetProperty("method").GetString()!)];
    }

    private async Task<(McpHarness Harness, McpClient Client)> StartAsync()
    {
        var harness = new McpHarness(PipeName, _vault!.Path);
        return (harness, await harness.StartAsync());
    }

    /// <summary>
    /// A large vault lists what fits, says it is not the whole list, and releases nothing.
    /// </summary>
    [Fact]
    public async Task ALargeVault_ListsWhatFitsAndSaysSoWithoutLeakingAField()
    {
        var (harness, client) = await StartAsync();
        await using var _ = harness;

        var call = await ListingCall.ReadAsync(client, harness, Token);
        var text = call.Text;

        Assert.False(call.Result.IsError, call.Report());
        Assert.Contains("search with text", call.Overview.GetProperty("more").GetString(), StringComparison.Ordinal);

        // The bridge may drop names from what the owner sent it, so the owner's line covers at least what the agent read.
        var shown = Assert.Single(_log!.Lines()).GetProperty("shown");
        Assert.InRange(call.Overview.GetProperty("items").GetArrayLength(), 1, shown.GetProperty("count").GetInt32());
        Assert.Equal(shown.GetProperty("count").GetInt32(), shown.GetProperty("items").GetArrayLength());

        // A listing is names. Nothing about running out of room turns it into a credential path.
        Assert.DoesNotContain(_sentinel, text, StringComparison.Ordinal);
        Assert.DoesNotContain(_sentinel, harness.Transcript, StringComparison.Ordinal);
        Assert.DoesNotContain(_sentinel, string.Join("\n", harness.AuditLines()), StringComparison.Ordinal);
        Assert.DoesNotContain(_sentinel, _log!.Text(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Listing a large vault does not cost the connection the approval already given on it.
    /// </summary>
    /// <remarks>
    /// The whole failure in one test. A grant is scoped to the connection the approver minted it
    /// for, and an over-size reply ended that connection — so the second request, which should have
    /// been answered from the cache without troubling anybody, went back to a person instead. The
    /// audit method is what settles it: <c>always-allowed</c> means "they chose Always allow on this",
    /// and <c>prompt</c> means they were asked twice.
    /// </remarks>
    [Fact]
    public async Task OnALargeVault_AConnectionSurvivesAListing()
    {
        var (harness, client) = await StartAsync();
        await using var _ = harness;

        _human.Answer = ApprovalAnswer.ApprovedOnce;

        var first = await client.CallToolAsync(ToolText.AskToolName, Ask(), cancellationToken: Token);
        Assert.Contains(_sentinel, TextOf(first), StringComparison.Ordinal);

        await client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token);

        var again = await client.CallToolAsync(ToolText.AskToolName, Ask(), cancellationToken: Token);
        Assert.Contains(_sentinel, TextOf(again), StringComparison.Ordinal);

        Assert.Equal(["prompt", "exposure", "prompt"], MethodsOf(harness));
        Assert.Equal(2, _human.Asked);
    }

    /// <summary>Answers however the test says, and counts how often it was asked.</summary>
    private sealed class ScriptedHuman : IApprovalChannel
    {
        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        internal int Asked { get; private set; }

        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            Asked++;

            return ValueTask.FromResult(new CardAnswer(Answer));
        }
    }
}
