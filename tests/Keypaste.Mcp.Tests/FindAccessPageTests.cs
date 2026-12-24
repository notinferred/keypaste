using Keypaste.Core;
using Keypaste.Core.Requests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>What a search shows when the app that answers is from before pages: it sends up to 25 items from the first, with no count of the rest.</summary>
[Trait("Level", "Integration")]
public sealed class FindAccessPageTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Five_items_are_shown_with_how_many_more_match_and_how_to_see_them()
    {
        await using var harness = new McpHarness();
        harness.Approver.Found = Sent(12, complete: true);
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var first = await client.CallToolAsync(ToolText.FindToolName, new Dictionary<string, object?> { ["text"] = "key" }, cancellationToken: Token);
        var last = await client.CallToolAsync(ToolText.FindToolName, new Dictionary<string, object?> { ["text"] = "key", ["after"] = "10" }, cancellationToken: Token);

        Assert.Equal(["KEY_00", "KEY_01", "KEY_02", "KEY_03", "KEY_04"], Names(first));
        Assert.Contains("keypaste: 7 more items match. To see the next, make the same search with after \"5\"", TextOf(first), StringComparison.Ordinal);
        Assert.Equal(["KEY_10", "KEY_11"], Names(last));
        Assert.DoesNotContain("more", TextOf(last), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_last_items_such_an_app_sends_are_not_called_all_there_are()
    {
        await using var harness = new McpHarness();
        harness.Approver.Found = Sent(25, complete: false);
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var last = await client.CallToolAsync(ToolText.FindToolName, new Dictionary<string, object?> { ["text"] = "key", ["after"] = "20" }, cancellationToken: Token);

        Assert.Equal(5, Names(last).Length);
        Assert.Contains(ToolText.FindIncomplete, TextOf(last), StringComparison.Ordinal);
    }

    private static FindReply Sent(int items, bool complete) => new(
        true,
        [.. Enumerable.Range(0, items).Select(n => new FoundAccess(new IndexedEntry(new ListedEntry(new EntryName("env/dev", $"KEY_{n:00}"), ["password"], []), ItemKind.Login, null, null), []))],
        string.Empty,
        complete);

    private static string[] Names(CallToolResult result) =>
        [.. result.StructuredContent!.Value.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("name").GetString()!)];

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));
}
