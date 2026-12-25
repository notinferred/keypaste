using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// Drives the real server over a real client, and asserts what an agent actually receives.
/// </summary>
/// <remarks>
/// <para>
/// <b>A denial here is one outcome among several.</b> An approver answers over a real pipe, so a
/// test that asserts a denial is telling it apart from the other outcomes the code can produce.
/// </para>
/// <para>
/// The listing path is still driven through a fake source <em>here</em>, because these tests are
/// about the bridge's own behaviour. The shipped path — names coming from a real vault through a
/// real approver — is exercised in <see cref="SecretHygieneTests"/>, where nothing is faked but the
/// human, so the sanitizer and exposure filter of THREATS.md T-7 are reached in the binary
/// keypaste actually ships.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ServerToolsTests
{
    /// <summary>A string that must never appear in anything the server says.</summary>
    internal const string Sentinel = "SENTINEL-PW-4c19f0";

    /// <summary>
    /// xUnit v3 requires every cancellable call to carry the test's own token, so that a hung
    /// server fails the test rather than the run. Routed through two helpers rather than repeated
    /// at thirty call sites.
    /// </summary>
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<CallToolResult> CallAsync(
        McpClient client,
        string tool,
        Dictionary<string, object?>? arguments = null) =>
        await client.CallToolAsync(tool, arguments, cancellationToken: Token);

    private static async Task<IList<McpClientTool>> ToolsAsync(McpClient client) =>
        await client.ListToolsAsync(cancellationToken: Token);

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static string MethodOf(string auditLine)
    {
        using var parsed = JsonDocument.Parse(auditLine);
        return parsed.RootElement.GetProperty("method").GetString()!;
    }

    private static Dictionary<string, object?> Credential(
        string entry = "k2_0123456789abcdef",
        string field = "password",
        string reason = "deploy the billing service to staging") =>
        new()
        {
            ["ids"] = new[] { entry + "#" + field },
            ["reason"] = reason,
        };

    /// <summary>
    /// The SDK runs two tool calls at the same time, and the approval flow is built on that fact.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Measured rather than assumed, and pinned here because the answer decides two things. It is
    /// the good news for the demo in <c>docs/demo.md</c>: a credential request parked for up to forty-five seconds
    /// waiting for a human does not stall the session, so the agent can keep working while the
    /// prompt is up. It is also the bad news for the approver: two requests really can race two
    /// prompts onto one screen, so single-in-flight is a load-bearing rule rather than a
    /// precaution, and everything the approval flow mutates has to be thread-safe.
    /// </para>
    /// <para>
    /// If this ever goes red, the approval flow's concurrency design is resting on a premise the
    /// SDK no longer holds — read it as a finding about the dependency, not as a flaky test.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task TwoToolCalls_RunAtTheSameTime()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        harness.Source.With("env/dev", "STRIPE_KEY");
        harness.Source.Hold = true;

        var parked = client.CallToolAsync(ToolText.FindToolName, cancellationToken: Token).AsTask();

        var entered = harness.Source.Entered.Wait(TimeSpan.FromSeconds(10), Token);

        Assert.True(entered, "the first call never reached the tool, so nothing was raced against anything");

        var second = client.CallToolAsync(
            ToolText.AskToolName,
            Credential(),
            cancellationToken: Token).AsTask();

        try
        {
            await second.WaitAsync(TimeSpan.FromSeconds(10), Token);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException("the second call did not complete while the first was still inside its tool: dispatch is serial", e);
        }
        finally
        {
            harness.Source.Held!.Set();
        }

        await parked;
    }

    /// <summary>The count matters as much as the names: another tool appearing by accident on a credential bridge is the failure worth catching.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_server_lists_five_tools_and_run_only_when_it_was_allowed(bool allowRun)
    {
        await using var harness = new McpHarness();
        var client = allowRun ? await harness.StartAsync("--allow-run") : await harness.StartAsync();

        var tools = await ToolsAsync(client);

        string[] expected = allowRun ? ["find", "run", "ask", "save", "change"] : ["find", "ask", "save", "change"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), tools.Select(tool => tool.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>Every conversation pays for the list before any tool is called, so it may not grow unnoticed.</summary>
    [Fact]
    public async Task The_whole_tool_list_costs_an_agent_little()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync("--allow-run");

        var tools = (await ToolsAsync(client)).Select(tool => tool.ProtocolTool).ToList();

        // As Claude Code sends them to the model, measured on the real one: a prefix on each name, and no titles or hints.
        var sent = tools.Sum(tool => $$"""{"name":"mcp__keypaste__{{tool.Name}}","description":"{{tool.Description}}","input_schema":{{tool.InputSchema.GetRawText()}}}""".Length);
        Assert.InRange(sent + client.ServerInstructions!.Length, 1, 3200);
    }

    /// <summary>Codex shows an agent the first 512 characters, and these are where it learns to look in keypaste before asking for a pasted key.</summary>
    [Fact]
    public async Task What_the_server_says_at_connection_fits_where_every_client_shows_it()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync("--allow-run");

        var said = client.ServerInstructions!;

        Assert.InRange(said.Length, 1, 512);
        Assert.Contains("look here first", said, StringComparison.Ordinal);
        Assert.Contains("before asking the user to paste one", said, StringComparison.Ordinal);
        Assert.Contains("put one in a file", said, StringComparison.Ordinal);
    }

    /// <summary>
    /// The SDK leaves annotations null, and the specification reads a missing
    /// <c>destructiveHint</c> and <c>openWorldHint</c> as true. This fails the day someone drops
    /// them, which is otherwise invisible until a client acts on the defaults.
    /// </summary>
    [Fact]
    public async Task EveryTool_SetsTheHintsTheSdkWouldOtherwiseLeaveHostile()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        foreach (var tool in await ToolsAsync(client))
        {
            var annotations = tool.ProtocolTool.Annotations;

            Assert.NotNull(annotations);

            // An item change can delete an item for good once the person allows it, and says so.
            Assert.Equal(tool.Name == ToolText.ChangeToolName, annotations.DestructiveHint);
            Assert.False(annotations.OpenWorldHint, $"{tool.Name} is marked open-world");
        }
    }

    /// <summary>
    /// An access attempt that ends in an exception is still an access attempt, and law 3 makes no
    /// exception for it.
    /// </summary>
    /// <remarks>
    /// The catch around the source only names <see cref="OperationCanceledException"/>, so anything
    /// else — an <see cref="IOException"/> out of a vault on a failing disk or a share that went
    /// away, a cryptographic failure out of KeePassLib — escapes before the audit line is appended.
    /// Nothing is released, so law 7 holds; the bridge fails silently rather than open, and this
    /// file's own documentation claims the opposite: "Log first, answer second, always."
    /// </remarks>
    [Fact]
    public async Task AnOverview_WhenTheSourceThrows_IsStillRefusedAndStillAudited()
    {
        await using var harness = new McpHarness();
        harness.Source.With("env/dev", "STRIPE_KEY");
        harness.Source.Throw = true;

        var client = await harness.StartAsync();
        var result = await CallAsync(client, ToolText.FindToolName);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.ApproverFailed, TextOf(result));
        Assert.Equal("failed", MethodOf(Assert.Single(harness.AuditLines())));
    }

    /// <summary>A listing whose exchange fails with an owner listening is recorded as failed, not as an owner nobody runs.</summary>
    [Fact]
    public async Task AListingWhoseExchangeFails_WithAnOwnerListening_IsRecordedAsFailed()
    {
        await using var approver = new FakeApprover();
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.DropsListings = true;
        approver.Start();
        await using var harness = new McpHarness(approver.PipeName);
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.FindToolName);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.ApproverFailed, TextOf(result));
        Assert.NotEmpty(approver.ListingsReceived);
        Assert.Equal("failed", MethodOf(Assert.Single(harness.AuditLines())));
    }

    /// <summary>A listing with nothing listening for its vault is the one recorded as having no approver.</summary>
    [Fact]
    public async Task AListingWithNothingListening_IsRecordedAsNoApprover()
    {
        await using var harness = new McpHarness("keypaste-nobody-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)));
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.FindToolName);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.NoApprover, TextOf(result));
        Assert.Equal("no-approver", MethodOf(Assert.Single(harness.AuditLines())));
    }

    /// <summary>A listing the agent withdrew, by closing the bridge's input, is recorded as cancelled and never sent.</summary>
    [Fact]
    public async Task AListingAfterTheClientsInputEnded_IsRecordedAsCancelled()
    {
        await using var approver = new FakeApprover();
        approver.Start();
        await using var harness = new McpHarness(approver.PipeName);
        var client = await harness.StartAsync();
        await harness.EndInputAsync();

        var result = await CallAsync(client, ToolText.FindToolName);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.Cancelled, TextOf(result));
        Assert.Empty(approver.ListingsReceived);
        Assert.Equal("cancelled", MethodOf(Assert.Single(harness.AuditLines())));
    }

    [Fact]
    public async Task AnOverview_WithALockedVault_RefusesAndExplainsWhy()
    {
        await using var harness = new McpHarness();
        harness.Source.With("env/dev", "STRIPE_KEY");
        harness.Source.Availability = VaultAvailability.Locked;

        var client = await harness.StartAsync();
        var result = await CallAsync(client, ToolText.FindToolName);

        Assert.True(result.IsError);
        Assert.StartsWith("Locked.", TextOf(result), StringComparison.Ordinal);
        Assert.DoesNotContain("STRIPE_KEY", TextOf(result), StringComparison.Ordinal);
    }

    /// <summary>At the bridge: under the default an item of a project shows the project's key and never the item's password, and an untagged one isn't shown at all.</summary>
    [Fact]
    public async Task UnderTheDefaultView_AProjectIsNamed_AndNothingElseOfItsItem()
    {
        await using var harness = new McpHarness();
        harness.Source
            .With("services", "Stripe", ["password", "STRIPE_SECRET_KEY"], ["env:billing", "env:billing:prod"])
            .With("env/dev", "LOOSE", ["password"], []);

        var client = await harness.StartAsync("--expose", EntryExposure.DefaultGlob);
        var answer = Answers.JsonOf(await CallAsync(client, ToolText.FindToolName));

        var project = Assert.Single(answer.GetProperty("projects").EnumerateArray());
        Assert.Equal("billing", project.GetProperty("name").GetString());
        Assert.Contains("prod", Answers.Strings(project, "environments"));
        Assert.Empty(answer.GetProperty("items").EnumerateArray());
        Assert.DoesNotContain("LOOSE", harness.Transcript, StringComparison.Ordinal);
    }

    /// <summary>
    /// The scoping assertion has to be "a name outside the glob does not appear", never "the
    /// exposure array has one element" — the latter passes with the filter wired to nothing.
    /// </summary>
    [Fact]
    public async Task AnOverview_NeverNamesAnythingOutsideTheExposure()
    {
        await using var harness = new McpHarness();
        harness.Source
            .With("env/dev", "IN_SCOPE_KEY")
            .With("personal", "bank-login")
            .With("servers/production", "root");

        var client = await harness.StartAsync();
        var text = TextOf(await CallAsync(client, ToolText.FindToolName));

        Assert.Contains("IN_SCOPE_KEY", text, StringComparison.Ordinal);
        Assert.DoesNotContain("bank-login", text, StringComparison.Ordinal);
        Assert.DoesNotContain("root", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWiderExposure_IsHonouredWhenTheHumanWroteOne()
    {
        await using var harness = new McpHarness();
        harness.Source.With("servers/staging", "web-deploy");

        var client = await harness.StartAsync("--expose", "servers/**");
        var text = TextOf(await CallAsync(client, ToolText.FindToolName));

        Assert.Contains("web-deploy", text, StringComparison.Ordinal);
    }

    /// <summary>With nobody to answer, the refusal names what fixes it, and asking again is then right.</summary>
    [Fact]
    public async Task WithNoAppAnswering_TheRefusalSaysToOpenKeypaste()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.AskToolName, Credential());

        Assert.True(result.IsError);
        Assert.Equal(ToolText.NoApprover, TextOf(result));
        Assert.Contains("open keypaste and unlock it, then ask again", TextOf(result), StringComparison.Ordinal);
    }

    /// <summary>A person said no: the agent is told so, that it isn't an error, and not to ask again, or it would loop on a considered refusal (THREATS.md T-11).</summary>
    [Fact]
    public async Task WhenAPersonSaysNo_TheAgentIsToldNotToAskAgain()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartRefusing(AuditMethod.Prompt);
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY"));

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(
            "The person denied this request by clicking Deny in keypaste. Nothing was given, and this isn't an error. Don't ask again or look for another way unless they tell you to. Go on without it, or ask them here.",
            TextOf(result));
    }

    /// <summary>
    /// Nobody decided anything - they were away from the keyboard - so this refusal deliberately
    /// does not tell the agent to give up. Paired with the test above so a change that made every
    /// refusal say the same thing goes red rather than quietly flattening the distinction.
    /// </summary>
    [Fact]
    public async Task WhenNobodyAnswers_TheAgentIsNotToldToGiveUp()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartRefusing(AuditMethod.TimedOut, "nobody answered inside the window");
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY"));
        var text = TextOf(result);

        Assert.NotEqual(true, result.IsError);
        Assert.Contains("Make the same call again once they're back", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Don't ask again", text, StringComparison.Ordinal);
    }

    /// <summary>save says only whether the person saved a value: the agent is told where, and never given it.</summary>
    [Fact]
    public async Task A_save_says_where_it_was_saved_and_a_refusal_that_it_was_not()
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync();
        harness.Approver.SaveAnswer = new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, "saved") { Where = "env/dev/stripe" };

        var saved = await CallAsync(client, ToolText.SaveToolName, new Dictionary<string, object?> { ["item"] = "env/dev/stripe", ["field"] = "STRIPE_KEY", ["reason"] = "the new key" });
        harness.Approver.SaveAnswer = new SaveReply(AuditDecision.Denied, AuditMethod.Prompt, "a person did not save a value there");
        var refused = await CallAsync(client, ToolText.SaveToolName, new Dictionary<string, object?> { ["item"] = "env/dev/stripe", ["field"] = "STRIPE_KEY", ["reason"] = "the new key" });
        var both = await CallAsync(client, ToolText.SaveToolName, new Dictionary<string, object?> { ["item"] = "env/dev/stripe", ["field"] = "STRIPE_KEY", ["project"] = "acme", ["reason"] = "x" });

        Assert.False(saved.IsError, TextOf(saved));
        Assert.Equal("""{"status":"saved","where":"env/dev/stripe"}""", TextOf(saved));
        Assert.Equal(ToolText.DeniedByHuman, TextOf(refused));
        Assert.True(both.IsError);
        Assert.Equal(2, harness.Approver.SavesReceived.Count);
    }

    /// <summary>
    /// A value an agent supplies through save reaches the owner once, and no result echoes it back: a save names the id ask and
    /// run take, a refusal says so, and neither the transcript nor the bridge's log holds it (S-0001j).
    /// </summary>
    [Fact]
    public async Task A_supplied_value_reaches_the_owner_and_no_tool_result_echoes_it()
    {
        const string supplied = "rk_test_SUPPLIED-ECHO-SENTINEL-77f0";
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync();
        harness.Approver.SaveAnswer = new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, "saved") { Where = "env/acme/dev", Reference = "kp://acme/STRIPE_KEY?id=q81mzt2a" };

        var saved = await CallAsync(client, ToolText.SaveToolName, new Dictionary<string, object?> { ["project"] = "acme", ["environment"] = "dev", ["key"] = "STRIPE_KEY", ["value"] = supplied, ["reason"] = "the key I just created" });
        harness.Approver.SaveAnswer = new SaveReply(AuditDecision.Denied, AuditMethod.Prompt, "a person did not save the value the agent supplied");
        var refused = await CallAsync(client, ToolText.SaveToolName, new Dictionary<string, object?> { ["project"] = "acme", ["environment"] = "dev", ["key"] = "STRIPE_KEY", ["value"] = supplied, ["reason"] = "the key I just created" });
        var empty = await CallAsync(client, ToolText.SaveToolName, new Dictionary<string, object?> { ["item"] = "env/dev/stripe", ["field"] = "STRIPE_KEY", ["value"] = "", ["reason"] = "x" });

        Assert.False(saved.IsError, TextOf(saved));
        Assert.Equal("""{"status":"saved","id":"kp://acme/dev/STRIPE_KEY"}""", TextOf(saved));
        Assert.Equal(ToolText.DeniedByHuman, TextOf(refused));
        Assert.True(empty.IsError);
        Assert.Equal(supplied, harness.Approver.SavesReceived.First().Value);
        Assert.Equal(2, harness.Approver.SavesReceived.Count);

        foreach (var result in new[] { saved, refused, empty })
        {
            Assert.DoesNotContain(supplied, TextOf(result), StringComparison.Ordinal);
            Assert.Null(result.StructuredContent);
        }

        Assert.DoesNotContain(supplied, harness.AuditText, StringComparison.Ordinal);
    }

    /// <summary>change says whether the change was made, in plain words for the unasked tag, and the bridge refuses a malformed call or a path it cannot see whole unasked (T-57).</summary>
    [Fact]
    public async Task An_item_change_says_whether_it_was_made_and_a_path_out_of_view_never_reaches_the_owner()
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync();
        harness.Approver.ChangeAnswer = new ItemChangeReply(AuditDecision.Granted, AuditMethod.Prompt, "changed") { Item = "env/dev/stripe" };

        var changed = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "env/dev/stripe", ["do"] = "trash", ["reason"] = "the key was revoked" });
        harness.Approver.ChangeAnswer = new ItemChangeReply(AuditDecision.Denied, AuditMethod.Prompt, "a person did not allow the change");
        var denied = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "env/dev/stripe", ["do"] = "expire", ["reason"] = "rotate it" });
        harness.Approver.ChangeAnswer = new ItemChangeReply(AuditDecision.Granted, AuditMethod.Allowed, "unasked") { Item = "env/dev/stripe" };
        var tagged = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "env/dev/stripe", ["do"] = "needs-update", ["reason"] = "rotate it" });
        var untagged = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "env/dev/stripe", ["do"] = "clear", ["reason"] = "rotated" });
        harness.Approver.ChangeAnswer = new ItemChangeReply(AuditDecision.Denied, AuditMethod.Failed, "the audit log could not be written, so nothing was changed");
        harness.Approver.Records = false;
        var unrecorded = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "env/dev/stripe", ["do"] = "needs-update", ["reason"] = "rotate it" });
        var malformed = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "env/dev/stripe", ["do"] = "rename", ["reason"] = "x" });
        var dated = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "env/dev/stripe", ["do"] = "delete", ["on"] = "2026-12-01", ["reason"] = "x" });
        var outside = await CallAsync(client, ToolText.ChangeToolName, new Dictionary<string, object?> { ["id"] = "personal/bank", ["do"] = "delete", ["reason"] = "x" });

        Assert.False(changed.IsError, TextOf(changed));
        Assert.All([changed, tagged, untagged], result => Assert.Equal("""{"status":"done"}""", TextOf(result)));
        Assert.Equal(ToolText.DeniedByHuman, TextOf(denied));
        Assert.True(unrecorded.IsError);
        Assert.Contains("Nothing was given or changed", TextOf(unrecorded), StringComparison.Ordinal);
        Assert.True(malformed.IsError);
        Assert.True(dated.IsError);
        Assert.True(outside.IsError);
        Assert.Equal(["move_to_recycle_bin", "mark_expired", "mark_needs_update", "clear_needs_update", "mark_needs_update"], harness.Approver.ChangesReceived.Select(change => change.Change));
        Assert.Equal(4, harness.AuditLines().Length);
    }

    [Fact]
    public async Task WhenAPersonSaysYes_TheFieldValueReachesTheAgent()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY"));

        Assert.False(result.IsError);
        Assert.Equal($$$"""{"status":"allowed","values":{"password":"{{{FakeApprover.Sentinel}}}"}}""", TextOf(result));

        // The one place an agent is told how to treat a value is the tool's own description, read before it asks.
        Assert.Contains("Never print, commit or repeat a value", ToolText.AskDescription, StringComparison.Ordinal);
    }

    /// <summary>A value given without asking claims no person's approval, and names no rule, which would tell an agent where to aim.</summary>
    [Fact]
    public async Task AnAllowedRelease_DoesNotClaimAPersonApprovedIt()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartAutomatic();
        var client = await harness.StartAsync();

        var text = TextOf(await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY")));

        Assert.Equal($$$"""{"status":"allowed","values":{"password":"{{{FakeApprover.Sentinel}}}"}}""", text);
    }

    /// <summary>
    /// The bridge sends the label the operator wrote, not the name the client asserted about itself.
    /// An agent's settings are kept under the first and never the second (THREATS.md T-3).
    /// </summary>
    [Fact]
    public async Task TheOperatorsLabel_ReachesTheApproverSeparatelyFromTheAssertedName()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY"));

        var forwarded = Assert.Single(harness.Approver.Received);

        Assert.Equal(McpHarness.ClientName, forwarded.ClientName, StringComparer.Ordinal);
        Assert.Equal(McpHarness.ClientLabel, forwarded.ClientLabel, StringComparer.Ordinal);
        Assert.NotEqual(forwarded.ClientName, forwarded.ClientLabel);
    }

    /// <summary>
    /// A reply its owner did not record is refused whatever it carried, and the bridge records the
    /// call itself: a value keypaste cannot record is one it does not hand over (THREATS.md T-6).
    /// </summary>
    [Fact]
    public async Task AReleaseItsOwnerDidNotRecord_IsRefused_AndRecordedByTheBridge()
    {
        await using var harness = new McpHarness();
        harness.Approver.Records = false;
        harness.Approver.StartAutomatic();
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY"));

        Assert.True(result.IsError);
        Assert.Equal(ToolText.AuditUnavailable, TextOf(result));
        Assert.DoesNotContain(FakeApprover.Sentinel, harness.Transcript, StringComparison.Ordinal);

        // The approver did release it, and the bridge threw it away rather than hand over something
        // nothing recorded.
        Assert.Single(harness.Approver.Received);

        var line = Assert.Single(harness.AuditLines());
        using var parsed = JsonDocument.Parse(line);
        Assert.Equal("denied", parsed.RootElement.GetProperty("decision").GetString());
        Assert.Equal("failed", parsed.RootElement.GetProperty("method").GetString());
        Assert.Equal("the vault's owner did not record this request", parsed.RootElement.GetProperty("reason").GetString());
        Assert.DoesNotContain(FakeApprover.Sentinel, line, StringComparison.Ordinal);
    }

    /// <summary>
    /// A call the bridge reaches after its client closed standard input is never sent to the owner, and the
    /// bridge records it as the client's withdrawal, as it records one cancelled before it was sent.
    /// </summary>
    [Fact]
    public async Task ACallAfterTheClientsInputEnded_IsNeverSent_AndIsRecordedAsCancelled()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();
        await harness.EndInputAsync();

        var result = await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY"));

        Assert.True(result.IsError);
        Assert.Equal(ToolText.Cancelled, TextOf(result));
        Assert.DoesNotContain(FakeApprover.Sentinel, harness.Transcript, StringComparison.Ordinal);
        Assert.Empty(harness.Approver.Received);
        Assert.Equal("cancelled", MethodOf(Assert.Single(harness.AuditLines())));
    }

    /// <summary>A listing its owner did not record names nothing to the agent, whatever the reply carried.</summary>
    [Fact]
    public async Task AListingItsOwnerDidNotRecord_NamesNothing()
    {
        await using var approver = new FakeApprover();
        approver.Records = false;
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.Start();
        await using var harness = new McpHarness(approver.PipeName);
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.FindToolName);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.AuditUnavailable, TextOf(result));
        Assert.DoesNotContain("STRIPE_KEY", harness.Transcript, StringComparison.Ordinal);
        Assert.Equal("failed", MethodOf(Assert.Single(harness.AuditLines())));
    }

    /// <summary>
    /// The agent's stated reason reaches the person who has to judge it, verbatim. If it did not,
    /// the approval prompt would be asking somebody to decide on less than the agent said.
    /// </summary>
    [Fact]
    public async Task TheAgentsStatedReason_ReachesTheApprover()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        await CallAsync(client,
            ToolText.AskToolName,
            Credential(entry: "env/dev/STRIPE_KEY", reason: "roll the billing key before the release"));

        var forwarded = Assert.Single(harness.Approver.Received);

        Assert.Equal("roll the billing key before the release", forwarded.Reason, StringComparer.Ordinal);
        Assert.Equal("env/dev/STRIPE_KEY", forwarded.Entry, StringComparer.Ordinal);
        Assert.Equal("password", forwarded.Field, StringComparer.Ordinal);
        Assert.Equal(McpHarness.ClientName, forwarded.ClientName, StringComparer.Ordinal);

        // The exposure travels with the request, because the approver has to re-apply it after it
        // resolves a handle - the bridge cannot check one without the vault.
        Assert.Equal(["env/**"], forwarded.Exposure);
    }

    /// <summary>
    /// A diagnostic that quotes what the agent sent would reflect attacker-controlled text back
    /// into the transcript, which is an injection channel of its own.
    /// </summary>
    [Fact]
    public async Task AnImpossibleField_IsRefusedWithoutBeingRepeated()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        var result = await CallAsync(client, ToolText.AskToolName, Credential(field: "seed\u0007<|im_start|>"));

        var text = TextOf(result);
        Assert.True(result.IsError);
        Assert.DoesNotContain("seed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("im_start", text, StringComparison.Ordinal);
        Assert.Equal("invalid-request", MethodOf(Assert.Single(harness.AuditLines())));
    }

    /// <summary>
    /// An entry outside the exposure never reaches the approver, so it never reaches a person.
    /// Refusing after prompting would still have let an agent put any entry name it liked in front
    /// of the user, which is most of what an attempt to mislead them would need.
    /// </summary>
    [Fact]
    public async Task AnEntryOutsideTheExposure_NeverReachesTheApprover()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        await CallAsync(client, ToolText.AskToolName, Credential(entry: "personal/bank"));
        await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/STRIPE_KEY"));

        // The bridge records its own refusal; the owner records the request it answered.
        Assert.Equal("out-of-scope", MethodOf(Assert.Single(harness.AuditLines())));

        // One request crossed the wire, not two. Asserting only the audit line would pass for a
        // bridge that forwarded both and discarded one answer.
        var forwarded = Assert.Single(harness.Approver.Received);
        Assert.Equal("env/dev/STRIPE_KEY", forwarded.Entry, StringComparer.Ordinal);
    }

    /// <summary>
    /// A call the bridge refuses itself, or that nothing answered, is one line in the bridge's log
    /// naming the client as it said and the exposure (T-3); one the owner answered is the owner's
    /// (<c>SessionAuthorityRecordsTests</c>).
    /// </summary>
    [Fact]
    public async Task EveryCallNothingAnswered_WritesOneAuditLine_NamingTheClientAndTheExposure()
    {
        await using var harness = new McpHarness();
        harness.Source.Availability = VaultAvailability.NoSession;
        harness.Source.Recorded = false;
        var client = await harness.StartAsync();

        await CallAsync(client, ToolText.FindToolName);
        await CallAsync(client, ToolText.AskToolName, Credential());

        var lines = harness.AuditLines();
        Assert.Equal(2, lines.Length);

        foreach (var line in lines)
        {
            using var parsed = JsonDocument.Parse(line);
            var root = parsed.RootElement;

            Assert.Equal(AuditRecord.SchemaVersion, root.GetProperty("v").GetInt32());
            Assert.Equal(McpHarness.ClientName, root.GetProperty("client").GetProperty("name").GetString());
            Assert.Equal(McpHarness.ClientVersion, root.GetProperty("client").GetProperty("version").GetString());
            Assert.Equal("denied", root.GetProperty("decision").GetString());
            Assert.Equal("env/**", root.GetProperty("exposure")[0].GetString());
        }
    }

    /// <summary>
    /// An out-of-scope name must not escape by any route: not in the listing, not in a refusal, and
    /// not into the audit log, which records the agent's own argument and never what the vault
    /// holds.
    /// </summary>
    /// <remarks>
    /// The sentinel is planted somewhere it could genuinely leak. Asserting the absence of a string
    /// that was never anywhere would prove nothing, which is the trap most "no secret leaked" tests
    /// fall into.
    /// </remarks>
    [Fact]
    public async Task AnOutOfScopeName_EscapesByNoRoute()
    {
        await using var harness = new McpHarness();
        harness.Source
            .With("env/dev", "IN_SCOPE_KEY")
            .With("personal", Sentinel);

        var client = await harness.StartAsync();

        var listing = TextOf(await CallAsync(client, ToolText.FindToolName));
        var refusal = TextOf(await CallAsync(client,
            ToolText.AskToolName,
            Credential(entry: "personal/" + Sentinel)));

        Assert.Contains("IN_SCOPE_KEY", listing, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, listing, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, refusal, StringComparison.Ordinal);

        // The agent named it itself in the second call, so the bridge's line for that refusal records
        // the argument - which is law 3 working, not a leak. The listing was the owner's to record.
        using var parsed = JsonDocument.Parse(Assert.Single(harness.AuditLines()));
        Assert.Equal(AuditTools.Credential, parsed.RootElement.GetProperty("tool").GetString());
        Assert.Equal("out-of-scope", parsed.RootElement.GetProperty("method").GetString());
    }

    /// <summary>
    /// A malformed call is still an access, and law 3 does not carve out an exception for calls
    /// that were refused before they were understood.
    /// </summary>
    [Fact]
    public async Task AMalformedCall_IsStillAudited()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        await CallAsync(client, ToolText.AskToolName, Credential(reason: string.Empty));

        var lines = harness.AuditLines();
        Assert.Single(lines);

        using var parsed = JsonDocument.Parse(lines[0]);
        Assert.Equal("invalid-request", parsed.RootElement.GetProperty("method").GetString());
    }

    /// <summary>A one-time code comes with how long it stays current, whatever its field is called.</summary>
    [Theory]
    [InlineData("GITHUB_2FA")]
    [InlineData("totp")]
    public async Task AOneTimeCode_SaysHowLongItStaysCurrent(string field)
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving(codeSeconds: 17);
        var client = await harness.StartAsync();

        var answer = Answers.JsonOf(await CallAsync(client, ToolText.AskToolName, Credential(entry: "env/dev/GITHUB", field: field)));

        Assert.Equal(17, answer.GetProperty("code_expires_in").GetInt32());
        Assert.Equal(FakeApprover.Sentinel, answer.GetProperty("values").GetProperty(field).GetString());
    }
}
