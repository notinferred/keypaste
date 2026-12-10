using System.Text;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// request_value through the real server and a real client: the agent is told what became of a value the person typed, and given a
/// reference when it was saved, and never the value, even from an owner whose reply wrongly carries one; only a stored value released
/// as a field's request reaches it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RequestValueToolTests
{
    private const string _typed = "SENTINEL-TYPED-7b3e";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, object?> _stripe = new() { ["project"] = "acme", ["stage"] = "dev", ["variable"] = "STRIPE_KEY", ["reason"] = "seed the database" };

    [Theory]
    [InlineData(ValueOutcome.UseOnce, "USE ONCE", "use_once")]
    [InlineData(ValueOutcome.Saved, "SAVED", "saved")]
    [InlineData(ValueOutcome.Linked, "LINKED", "linked")]
    [InlineData(ValueOutcome.Reused, "SAVED", "reused")]
    public async Task What_became_of_a_typed_value_is_said_and_the_value_never_is(ValueOutcome outcome, string said, string structured)
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync();

        // An owner that wrongly sends the typed value back: the frame drops it before the bridge reads it.
        harness.Approver.ValueAnswer = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "typed")
        {
            Outcome = outcome,
            Value = _typed,
            Reference = outcome == ValueOutcome.UseOnce ? null : "kp://acme/STRIPE_KEY?id=abcdefgh",
        };

        var result = await client.CallToolAsync(ToolText.ValueToolName, _stripe, cancellationToken: Token);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result);

        Assert.False(result.IsError, TextOf(result));
        Assert.Contains(said, TextOf(result), StringComparison.Ordinal);
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(_typed)));
        Assert.Equal(structured, result.StructuredContent!.Value.GetProperty("outcome").GetString());

        if (outcome != ValueOutcome.UseOnce)
        {
            Assert.Contains("kp://acme/STRIPE_KEY?id=abcdefgh", TextOf(result), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(_typed, harness.AuditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stored_value_released_as_a_field_s_request_reaches_the_agent()
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync();
        harness.Approver.ValueAnswer = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "released") { Outcome = ValueOutcome.Released, Value = ServerToolsTests.Sentinel };

        var result = await client.CallToolAsync(ToolText.ValueToolName, _stripe, cancellationToken: Token);

        Assert.False(result.IsError);
        Assert.Contains(ServerToolsTests.Sentinel, TextOf(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_denial_and_a_refusal_for_a_name_denied_earlier_say_not_to_ask_again()
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var denied = await client.CallToolAsync(ToolText.ValueToolName, _stripe, cancellationToken: Token);
        harness.Approver.ValueAnswer = new ValueReply(AuditDecision.Denied, AuditMethod.NameDenied, "the person denied it at 14:02, and keypaste won't ask again until the vault locks");
        var unasked = await client.CallToolAsync(ToolText.ValueToolName, _stripe, cancellationToken: Token);

        Assert.True(denied.IsError);
        Assert.Contains("Do not ask again", TextOf(denied), StringComparison.Ordinal);
        Assert.True(unasked.IsError);
        Assert.Contains("without asking", TextOf(unasked), StringComparison.Ordinal);
        Assert.Contains("14:02", TextOf(unasked), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_owner_is_told_whether_this_bridge_offers_the_run_tool_use_once_needs(bool allowRun)
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = allowRun ? await harness.StartAsync("--allow-run") : await harness.StartAsync();

        await client.CallToolAsync(ToolText.ValueToolName, _stripe, cancellationToken: Token);

        Assert.Equal(allowRun, Assert.Single(harness.Approver.ValuesReceived).AllowRun);
    }

    [Fact]
    public async Task A_request_naming_a_variable_and_a_field_never_reaches_the_owner()
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var both = await client.CallToolAsync(ToolText.ValueToolName, new Dictionary<string, object?>(_stripe) { ["item"] = "work/stripe", ["field"] = "password" }, cancellationToken: Token);

        Assert.True(both.IsError);
        Assert.Empty(harness.Approver.ValuesReceived);
    }

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));
}
