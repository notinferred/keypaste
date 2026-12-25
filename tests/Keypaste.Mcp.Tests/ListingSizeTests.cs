using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// What an agent is told when a vault holds more names than one reply can carry.
/// </summary>
/// <remarks>
/// <para>
/// Through a real MCP client, a real <see cref="ApproverListener"/>, a real named pipe and the real
/// <c>ApproverEntryNameSource</c> — <c>McpHarness(pipeName)</c> leaves nothing faked but the human.
/// That matters here more than usual: the defect lived between the encoder and the framer, so a
/// test driving the tool against an in-process source would have encoded nothing and proved nothing.
/// </para>
/// <para>
/// Before a listing reply was bounded by what one frame carries, an over-size reply threw
/// inside the listener's write, took the connection down with
/// its grants, was retried once onto a fresh connection with the same result, and reached the agent
/// as "something went wrong while asking a person". Every assertion below distinguishes that from a
/// bounded reply that says what it left out.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ListingSizeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    /// <summary>Names shaped as an ordinary vault's are: ninety-eight encoded bytes each, with no fields or tags.</summary>
    private static IReadOnlyList<ListedEntry> Crowd(int count, string group = "env/dev/services") =>
        [.. Enumerable.Range(0, count)
            .Select(i => new ListedEntry(new EntryName(group, $"SERVICE_ACCOUNT_ACCESS_TOKEN_AB_{i:D4}"), [], []))];

    /// <summary>Stands up an approver holding the given names, and a bridge pointed at it.</summary>
    private static async Task<(FakeApprover Approver, McpHarness Harness, McpClient Client)> ConnectedAsync(
        IReadOnlyList<ListedEntry> names,
        string exposure = "env/**")
    {
        var approver = new FakeApprover { Names = new NamesReply(true, names, string.Empty, true) };
        approver.StartApproving();

        var harness = new McpHarness(approver.PipeName);
        var client = await harness.StartAsync("--expose", exposure);

        return (approver, harness, client);
    }

    /// <summary>Stands up a bridge pointed at a pipe nobody is listening on.</summary>
    /// <remarks>
    /// <see cref="FakeApprover"/>'s constructor allocates a name and binds nothing — the listener is
    /// built inside <c>Start()</c> — so not starting it is how a bridge finds nobody home.
    /// </remarks>
    private static async Task<(FakeApprover Approver, McpHarness Harness, McpClient Client)> UnansweredAsync()
    {
        var approver = new FakeApprover();
        var harness = new McpHarness(approver.PipeName);

        return (approver, harness, await harness.StartAsync("--expose", "env/**"));
    }

    /// <summary>
    /// A vault too big for one reply is shown by the names that fit, not as an empty one, and the agent is told it
    /// is not the whole list and how to find the rest.
    /// </summary>
    [Fact]
    public async Task AVaultTooBigForOneReply_StillListsTheNamesThatFit()
    {
        var (approver, harness, client) = await ConnectedAsync(Crowd(1000));
        await using var _ = approver;
        await using var __ = harness;

        var call = await ListingCall.ReadAsync(client, harness, Token);

        Assert.False(call.Result.IsError, call.Report());
        Assert.Equal(FindTool.MaximumListed, call.Overview.GetProperty("items").GetArrayLength());
        Assert.Contains("SERVICE_ACCOUNT_ACCESS_TOKEN_AB_0000", call.Text, StringComparison.Ordinal);
        Assert.Contains("search with text", call.Overview.GetProperty("more").GetString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A listing that nearly fills one message is counted exactly, since its owner said it was whole.
    /// </summary>
    /// <remarks>
    /// Whether a listing is complete is the owner's claim, never a count the bridge compares with a
    /// cap. Seven hundred short names with their handles are most of the 711 that fit one frame.
    /// </remarks>
    [Fact]
    public async Task AListingThatNearlyFillsAMessage_IsCountedExactly()
    {
        var (approver, harness, client) = await ConnectedAsync(
            [.. Enumerable.Range(0, 700).Select(i => new ListedEntry(new EntryName("env/dev", $"KEY_{i:D4}"), [], []))]);

        await using var _ = approver;
        await using var __ = harness;

        var call = await ListingCall.ReadAsync(client, harness, Token);

        Assert.Equal(700 - FindTool.MaximumListed, call.Overview.GetProperty("more").GetInt32());
    }

    /// <summary>
    /// Names the approver dropped stay reported as missing even when the bridge filters more out.
    /// </summary>
    /// <remarks>
    /// The other direction of the same defect, and the one that was a silent omission. The bridge
    /// compared its post-filter count against its cap, so filtering anything out moved the count off
    /// that boundary and the answer came back claiming to be complete — while the approver had
    /// already cut the list short upstream, where the bridge could not see it. Here several hundred
    /// of the names are outside the exposure, so the two counts cannot coincide.
    /// </remarks>
    [Fact]
    public async Task NamesTheApproverDropped_AreNotHiddenByTheBridgesOwnFilter()
    {
        var mixed = Crowd(1500).Concat(Crowd(500, "personal/banking")).ToArray();
        var (approver, harness, client) = await ConnectedAsync(mixed);

        await using var _ = approver;
        await using var __ = harness;

        var call = await ListingCall.ReadAsync(client, harness, Token);

        Assert.Equal(JsonValueKind.String, call.Overview.GetProperty("more").ValueKind);
        Assert.DoesNotContain("personal/banking", call.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// One name too big for any frame leaves an answer that says something is missing, not one that reads as
    /// an empty vault.
    /// </summary>
    [Fact]
    public async Task ASingleEnormousName_LeavesAnEmptyButHonestListing()
    {
        var enormous = new ListedEntry(new EntryName("env/dev", new string('A', 100_000)), [], []);
        var (approver, harness, client) = await ConnectedAsync([enormous]);

        await using var _ = approver;
        await using var __ = harness;

        var call = await ListingCall.ReadAsync(client, harness, Token);

        Assert.False(call.Result.IsError, call.Report());
        Assert.Empty(call.Overview.GetProperty("items").EnumerateArray());
        Assert.Contains("search with text", call.Overview.GetProperty("more").GetString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// An answer that is not an overview says which refusal it was.
    /// </summary>
    /// <remarks>
    /// This is the shape a failure once seen on <c>windows-2025</c> had — an error result where a
    /// bounded listing was due — reached here on purpose by pointing the bridge at a pipe nobody
    /// answers. What is asserted is not that the reply was wrong but that the assertion tripping
    /// over it names the path: eight refusals reach this shape, and the audit method alone cannot
    /// separate three of them.
    /// </remarks>
    [Fact]
    public async Task AnAnswerThatIsNotAnOverview_SaysWhatCameBackInstead()
    {
        var (approver, harness, client) = await UnansweredAsync();
        await using var _ = approver;
        await using var __ = harness;

        var call = await ListingCall.ReadAsync(client, harness, Token);

        var complaint = Assert.Throws<InvalidOperationException>(() => call.Overview).Message;

        // The whole constant, not a fragment: the quoted bound has to hold a refusal entire, or the
        // two Failed causes stop being distinguishable at exactly the point somebody needs them.
        Assert.Contains(ToolText.NoApprover, complaint, StringComparison.Ordinal);
        Assert.Contains("no-approver", complaint, StringComparison.Ordinal);
        Assert.Contains("isError: True", complaint, StringComparison.Ordinal);

        // A diagnostic, not a dump. The success shape on this fixture is seventy-six kilobytes.
        Assert.True(complaint.Length < 1200, $"the report was {complaint.Length} characters long");
    }

    /// <summary>
    /// The diagnostic carries no field value, on a harness that has released one.
    /// </summary>
    /// <remarks>
    /// It is printed into a CI run log, which is the one place a test's failure message is read by
    /// people who were not running the test. The audit log and the transcript both hold the released
    /// value by the time the listing is refused here, so a report that reached for either would say
    /// so — which is why it reaches for neither.
    /// </remarks>
    [Fact]
    public async Task TheDiagnostic_CarriesNoFieldValue()
    {
        // Names is left at its default, which is a locked vault: the credential succeeds and the
        // listing that follows it is refused.
        var approver = new FakeApprover();
        approver.StartApproving();

        var harness = new McpHarness(approver.PipeName);
        var client = await harness.StartAsync("--expose", "env/**");

        await using var _ = approver;
        await using var __ = harness;

        var released = await client.CallToolAsync(
            ToolText.AskToolName,
            new Dictionary<string, object?>
            {
                ["ids"] = new[] { "env/dev/STRIPE_KEY#password" },
                ["reason"] = "deploy the billing service to staging",
            },
            cancellationToken: Token);

        Assert.Contains(FakeApprover.Sentinel, TextOf(released), StringComparison.Ordinal);

        var call = await ListingCall.ReadAsync(client, harness, Token);

        Assert.DoesNotContain(FakeApprover.Sentinel, call.Report(), StringComparison.Ordinal);
    }
}
