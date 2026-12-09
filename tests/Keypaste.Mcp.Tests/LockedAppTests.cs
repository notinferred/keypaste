using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// A bridge about to refuse its agent because nothing holds the vault puts a row on the unlock screen of the app open and locked on
/// that vault, and the agent is told to unlock it there; the call is refused and recorded as it was before.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LockedAppTests
{
    private const string _nobody = "the keypaste app does not have the vault unlocked";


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

    private static LockedAppEndpoint Listen(string name, McpHarness harness, WaitingToUnlock waiting) =>
        LockedAppEndpoint.Listen(name, VaultIdentity.Of(Path.GetDirectoryName(harness.AuditPath)!, harness.VaultPath), waiting, _ => { }, _ => { });

    [Fact]
    public async Task WithTheAppLockedOnThisVault_EachRefusalSaysToUnlockItThere_AndIsRecordedAsBefore()
    {
        await using var harness = WithNobodyHoldingTheVault();
        var client = await harness.StartAsync("--allow-run");
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(harness.LockedAppName!, harness, waiting);

        var results = await AskEveryWayAsync(client, harness);

        Assert.All(results, result => Assert.True(result.IsError));
        Assert.Equal([ToolText.AppLocked, ToolText.AppLocked, ToolText.AppLockedForListing], results.Select(TextOf));

        var lines = harness.AuditLines().Select(Line).ToList();
        Assert.Equal(
            [
                (AuditTools.Credential, "denied", "no-approver"),
                (AuditTools.Run, "denied", "no-approver"),
                (AuditTools.List, "denied", "no-approver"),
            ],
            lines.Select(line => (Text(line, "tool"), Text(line, "decision"), Text(line, "method"))));
        Assert.Equal((_nobody, _nobody, ToolText.NoApproverForListing), (Text(lines[0], "reason"), Text(lines[1], "reason"), Text(lines[2], "reason")));

        Assert.Equal(results.Count, await RowsBeforeOursAsync(harness.LockedAppName!, waiting));
    }

    [Fact]
    public async Task AnOwnerThatAnswers_NeverTellsTheLockedApp()
    {
        await using var approver = new FakeApprover();
        approver.Start();
        await using var harness = new McpHarness(approver.PipeName) { InItsOwnHome = true };
        var client = await harness.StartAsync("--allow-run");
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = Listen(harness.LockedAppName!, harness, waiting);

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
        using var app = Listen(another, harness, waiting);

        var results = await AskEveryWayAsync(client, harness);

        Assert.NotEqual(harness.LockedAppName, another);
        Assert.Equal([ToolText.NoApprover, ToolText.NoApprover, ToolText.NoApproverForListing], results.Select(TextOf));

        Assert.Equal(0, await RowsBeforeOursAsync(another, waiting));
    }
}
