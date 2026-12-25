using Keypaste.Core.Audit;
using Keypaste.Mcp.Tools;
using ModelContextProtocol;
using Xunit;
using static Keypaste.Mcp.Tests.Answers;

namespace Keypaste.Mcp.Tests;

/// <summary>The tool names of keypaste 1.0, which an agent may still remember: each does nothing and says what to call now.</summary>
[Trait("Level", "Integration")]
public sealed class RetiredToolsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> Names => [.. RetiredTools.Names];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task An_old_name_does_nothing_and_says_which_tool_to_call(string name)
    {
        await using var harness = new McpHarness();
        harness.Source.With("env/dev", "STRIPE_KEY");
        harness.Approver.StartApproving();
        var client = await harness.StartAsync("--allow-run");
        var arguments = new Dictionary<string, object?> { ["entry"] = "env/dev/STRIPE_KEY", ["field"] = "password", ["reason"] = "deploy" };

        var result = await client.CallToolAsync(name, arguments, cancellationToken: Token);
        var listed = (await client.ListToolsAsync(cancellationToken: Token)).Select(tool => tool.Name).ToList();

        Assert.True(result.IsError);
        Assert.StartsWith($"{name} no longer exists and did nothing. Call ", TextOf(result), StringComparison.Ordinal);
        Assert.Contains(listed, tool => TextOf(result).Contains($"Call {tool} with", StringComparison.Ordinal));
        Assert.DoesNotContain(name, listed);
        Assert.Equal((0, 0), (harness.Approver.Attaches, harness.Source.Calls));
        Assert.DoesNotContain(FakeApprover.Sentinel, harness.Transcript, StringComparison.Ordinal);
        Assert.Empty(harness.AuditLines());
    }

    [Fact]
    public void Every_tool_of_1_0_but_run_is_answered() =>
        Assert.Equal(
            [AuditTools.Find, AuditTools.List, "request_attachment", AuditTools.Credential, AuditTools.ItemChange, AuditTools.Set, AuditTools.Save, AuditTools.Value],
            RetiredTools.Names.Order(StringComparer.Ordinal));

    [Fact]
    public async Task A_name_keypaste_never_had_is_a_protocol_error()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        await Assert.ThrowsAsync<McpProtocolException>(async () => await client.CallToolAsync("read_everything", cancellationToken: Token));
    }
}
