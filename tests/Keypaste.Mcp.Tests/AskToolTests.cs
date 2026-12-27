using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static Keypaste.Mcp.Tests.Answers;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// <c>ask</c> over a real MCP client and a fake owner on a real pipe: a malformed request never reaches the owner, a set carries every
/// value or none, and a value the person typed is never told to the agent, even by an owner whose reply wrongly carries one.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AskToolTests
{
    private const string _first = "SET_SENTINEL_FIRST_7d21";
    private const string _second = "SET_SENTINEL_SECOND_7d21";
    private const string _typed = "SENTINEL-TYPED-7b3e";
    private const string _key = "kp://acme/dev/STRIPE_KEY";

    private static readonly string _stripe = TestItems.HandleOf(new EntryName("env/dev", "STRIPE_KEY"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<CallToolResult> AskAsync(McpClient client, params string[] ids) =>
        client.CallToolAsync(ToolText.AskToolName, new Dictionary<string, object?> { ["ids"] = ids, ["reason"] = "seed the database" }, cancellationToken: Token).AsTask();

    /// <summary>A vault whose project acme holds these keys in dev.</summary>
    private static NamesReply Holding(params string[] keys) =>
        new(true, [new ListedEntry(new EntryName("env/acme", "dev").WithId(), keys, ["env:acme:dev"])], string.Empty, true);

    private static SetReply Released(params (string Entry, string Field, string Value)[] fields) => new()
    {
        Decision = AuditDecision.Granted,
        Method = AuditMethod.Prompt,
        Reason = "a person approved this one set",
        Fields = [.. fields.Select(field => new SetField { Entry = field.Entry, Field = field.Field, Value = field.Value })],
    };

    [Fact]
    public async Task The_tool_takes_one_to_four_ids_and_is_never_read_only()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        var tool = Assert.Single(await client.ListToolsAsync(cancellationToken: Token), each => each.Name == ToolText.AskToolName).ProtocolTool;

        Assert.False(tool.Annotations!.ReadOnlyHint);
        Assert.False(tool.Annotations.IdempotentHint);
        Assert.False(tool.Annotations.DestructiveHint);
        Assert.False(tool.Annotations.OpenWorldHint);
        Assert.Contains("one to four", tool.Description, StringComparison.Ordinal);
        Assert.Equal(["ids", "reason"], tool.InputSchema.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
    }

    /// <summary>What became of a typed value is said, with the id ask and run take, whatever reference the owner has for it.</summary>
    [Theory]
    [InlineData(ValueOutcome.Saved)]
    [InlineData(ValueOutcome.Reused)]
    public async Task What_became_of_a_typed_value_is_said_and_the_value_never_is(ValueOutcome outcome)
    {
        await using var harness = new McpHarness();
        harness.Approver.Names = Holding("DATABASE_URL");
        harness.Approver.Start();
        var client = await harness.StartAsync();

        // An owner that wrongly sends the typed value back: the frame drops it before the bridge reads it.
        harness.Approver.ValueAnswer = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "typed") { Outcome = outcome, Value = _typed, Reference = "kp://acme/STRIPE_KEY?id=abcdefgh" };

        var result = await AskAsync(client, _key);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("saved", JsonOf(result).GetProperty("status").GetString());
        Assert.DoesNotContain(_typed, harness.Transcript, StringComparison.Ordinal);
        Assert.DoesNotContain(_typed, harness.AuditText, StringComparison.Ordinal);

        Assert.Equal(_key, JsonOf(result).GetProperty("id").GetString());
        var sent = Assert.Single(harness.Approver.ValuesReceived);
        Assert.Equal(("acme", "dev", "STRIPE_KEY"), (sent.Project, sent.Stage, sent.Variable));
    }

    [Fact]
    public async Task A_projects_key_the_person_allows_reaches_the_agent_under_its_name()
    {
        await using var harness = new McpHarness();
        harness.Approver.Names = Holding("STRIPE_KEY");
        harness.Approver.ValueAnswer = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "released") { Outcome = ValueOutcome.Released, Value = _first };
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, _key);

        Assert.Equal($$$"""{"status":"allowed","values":{"STRIPE_KEY":"{{{_first}}}"}}""", TextOf(result));
    }

    /// <summary>A mistyped name would otherwise open a card asking the person to type a value for a key nobody meant.</summary>
    [Theory]
    [InlineData("kp://acme/dev/STRIPE_KEYS")]
    [InlineData("kp://acme/dev/stripe_key")]
    [InlineData("kp://acmee/dev/STRIPE_KEY")]
    public async Task A_mistyped_name_is_answered_with_the_closest_one_before_anybody_is_asked(string id)
    {
        await using var harness = new McpHarness();
        harness.Approver.Names = Holding("STRIPE_KEY", "DATABASE_URL");
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, id);

        Assert.True(result.IsError);
        Assert.Contains($"Closest: {_key}.", TextOf(result), StringComparison.Ordinal);
        Assert.Empty(harness.Approver.ValuesReceived);
        Assert.Single(harness.AuditLines());
    }

    /// <summary>The person's no is an answer to the agent, and every other refusal is an error it can show.</summary>
    [Fact]
    public async Task A_denial_is_the_persons_own_words_and_the_wait_after_it_is_an_error()
    {
        await using var harness = new McpHarness();
        harness.Approver.Names = Holding("STRIPE_KEY");
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var denied = await AskAsync(client, _key);
        harness.Approver.ValueAnswer = new ValueReply(AuditDecision.Denied, AuditMethod.Cooldown, "the same request was refused a moment ago and can be asked again in 40 seconds");
        var unasked = await AskAsync(client, _key);

        Assert.NotEqual(true, denied.IsError);
        Assert.Equal(ToolText.DeniedByHuman, TextOf(denied));
        Assert.True(unasked.IsError);
        Assert.Equal(
            """{"status":"not asked","why":"the same request was refused a moment ago and can be asked again in 40 seconds","next":"Go on without it, or ask the person here. Ask again after that time only if they tell you to."}""",
            TextOf(unasked));
    }

    [Fact]
    public async Task An_allowed_set_returns_every_value_by_its_id_when_names_repeat()
    {
        await using var harness = new McpHarness();
        harness.Approver.SetAnswer = Released(("env/dev/STRIPE_KEY", "password", _first), ("env/dev/STRIPE_WEBHOOK", "password", _second));
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, $"{_stripe}#password", "env/dev/STRIPE_WEBHOOK");

        var values = JsonOf(result).GetProperty("values");
        Assert.Equal((_first, _second), (values.GetProperty($"{_stripe}#password").GetString(), values.GetProperty("env/dev/STRIPE_WEBHOOK").GetString()));

        var sent = Assert.Single(harness.Approver.SetsReceived);
        Assert.Equal([new SetItem(_stripe, "password"), new SetItem("env/dev/STRIPE_WEBHOOK", "password")], sent.Items);
        Assert.Equal(["env/**"], sent.Exposure);
        Assert.Equal("seed the database", sent.Reason);
        Assert.Empty(harness.AuditLines());
    }

    /// <summary>A project's keys are asked for by the item that holds them, so one card covers them all.</summary>
    [Fact]
    public async Task Several_keys_of_a_project_are_one_request()
    {
        await using var harness = new McpHarness();
        harness.Approver.Names = Holding("STRIPE_KEY", "DATABASE_URL");
        var held = EntryHandle.For(harness.Approver.Names.Names[0].Name);
        harness.Approver.SetAnswer = Released((held, "STRIPE_KEY", _first), (held, "DATABASE_URL", _second));
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, _key, "kp://acme/dev/DATABASE_URL");

        var values = JsonOf(result).GetProperty("values");
        Assert.Equal((_first, _second), (values.GetProperty("STRIPE_KEY").GetString(), values.GetProperty("DATABASE_URL").GetString()));
        Assert.Equal([new SetItem(held, "STRIPE_KEY"), new SetItem(held, "DATABASE_URL")], Assert.Single(harness.Approver.SetsReceived).Items);
    }

    public static TheoryData<string[], string> Malformed => new()
    {
        { [], "1 to 6" },
        { [.. Enumerable.Range(0, SetRequestRules.MaximumFields + 1).Select(index => $"env/dev/STRIPE_KEY#F{index}")], "1 to 6" },
        { ["env/dev/STRIPE_KEY#attachment/a.pem", "env/dev/STRIPE_KEY#password"], "attachment by itself" },
        { ["env/dev/STRIPE_KEY#password", "env/dev/STRIPE_KEY#password"], "once" },
        { ["#password"], "ids from find" },
        { ["kp://acme"], "ids" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task A_malformed_request_is_refused_without_asking_the_owner(string[] ids, string said)
    {
        await using var harness = new McpHarness();
        harness.Approver.SetAnswer = Released(("a", "password", _first), ("b", "password", _second));
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, ids);

        Assert.True(result.IsError);
        Assert.Contains(said, TextOf(result), StringComparison.Ordinal);
        Assert.Empty(harness.Approver.SetsReceived);
        Assert.Empty(harness.Approver.Received);
        Assert.Single(harness.AuditLines());
    }

    [Fact]
    public async Task A_set_the_owner_did_not_record_gives_nothing_and_the_bridge_records_it()
    {
        await using var harness = new McpHarness();
        harness.Approver.SetAnswer = Released(("a", "password", _first), ("b", "password", _second));
        harness.Approver.Records = false;
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, $"{_stripe}#password", $"{_stripe}#url");

        Assert.True(result.IsError);
        Assert.Equal(ToolText.AuditUnavailable, TextOf(result));
        Assert.DoesNotContain(_first, harness.Transcript, StringComparison.Ordinal);

        using var line = JsonDocument.Parse(Assert.Single(harness.AuditLines()));
        Assert.Equal((AuditTools.Set, McpAudit.Unrecorded), (line.RootElement.GetProperty("tool").GetString(), line.RootElement.GetProperty("reason").GetString()));
    }

    /// <summary>A grant that does not carry exactly the values asked for is no grant, and the bridge records the refusal itself.</summary>
    [Fact]
    public async Task A_grant_missing_a_value_gives_none()
    {
        await using var harness = new McpHarness();
        harness.Approver.SetAnswer = Released(("a", "password", _first), ("b", "password", _second));
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, $"{_stripe}#password", $"{_stripe}#url", $"{_stripe}#username");

        Assert.True(result.IsError);
        Assert.DoesNotContain(_first, harness.Transcript, StringComparison.Ordinal);
        Assert.Single(harness.AuditLines());
    }

    [Theory]
    [InlineData(AuditMethod.OutOfScope)]
    [InlineData(AuditMethod.Blocked)]
    [InlineData(AuditMethod.Prompt)]
    public async Task An_owners_refusal_of_a_set_says_what_to_do_next(AuditMethod method)
    {
        await using var harness = new McpHarness();
        harness.Approver.SetAnswer = new SetReply { Decision = AuditDecision.Denied, Method = method, Reason = "refused" };
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, $"{_stripe}#password", $"{_stripe}#url");

        Assert.Equal(method != AuditMethod.Prompt, result.IsError == true);
        Assert.Equal(method == AuditMethod.OutOfScope ? ToolText.NotTogether : ToolText.Refusal(method), TextOf(result));
        Assert.Empty(harness.AuditLines());
    }

    /// <summary>The agent was told only that something went wrong. The owner's words hold names, so they travel as one JSON string.</summary>
    [Fact]
    public async Task A_field_the_item_lacks_is_answered_with_what_it_has()
    {
        const string Reason = "the item has no value in that field; it has password, username";
        await using var harness = new McpHarness();
        harness.Approver.StartRefusing(AuditMethod.InvalidRequest, Reason);
        var client = await harness.StartAsync();

        var result = await AskAsync(client, $"{_stripe}#API_TOKEN");

        Assert.True(result.IsError);
        Assert.Equal(("not asked", Reason), (JsonOf(result).GetProperty("status").GetString(), JsonOf(result).GetProperty("why").GetString()));
    }

    /// <summary>The app says how many an agent may ask for, so the bridge sends what any setting could allow and tells the agent the number it is refused with.</summary>
    [Fact]
    public async Task More_than_the_default_is_the_apps_to_decide_and_its_number_reaches_the_agent()
    {
        await using var harness = new McpHarness();
        harness.Approver.SetAnswer = new SetReply { Decision = AuditDecision.Denied, Method = AuditMethod.InvalidRequest, Reason = SetRequestRules.TooMany(5, 4) };
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, [.. Enumerable.Range(0, 5).Select(index => $"{_stripe}#F{index}")]);

        Assert.True(result.IsError);
        Assert.Equal(5, Assert.Single(harness.Approver.SetsReceived).Items.Count);
        Assert.Equal(("not asked", "this agent may ask for at most 4 values at once, and this request names 5; ask for fewer"), (JsonOf(result).GetProperty("status").GetString(), JsonOf(result).GetProperty("why").GetString()));
        Assert.Empty(harness.AuditLines());
    }

    /// <summary>An app from before the setting drops a request for more than it can read, which gives nothing, is recorded, and tells the agent what works.</summary>
    [Fact]
    public async Task An_app_that_cannot_read_so_many_gives_nothing_and_the_agent_is_told_what_works()
    {
        await using var harness = new McpHarness();
        harness.Approver.DropsSetsOver = SetRequestRules.DefaultFields;
        harness.Approver.Start();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, [.. Enumerable.Range(0, 5).Select(index => $"{_stripe}#F{index}")]);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.ManyUnanswered, TextOf(result));
        Assert.Single(harness.AuditLines());
    }

    [Fact]
    public async Task With_nobody_holding_the_vault_a_set_is_refused_and_recorded()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        var result = await AskAsync(client, $"{_stripe}#password", $"{_stripe}#url");

        Assert.True(result.IsError);
        Assert.Equal(ToolText.NoApprover, TextOf(result));

        using var line = JsonDocument.Parse(Assert.Single(harness.AuditLines()));
        Assert.Equal((AuditTools.Set, "no-approver"), (line.RootElement.GetProperty("tool").GetString(), line.RootElement.GetProperty("method").GetString()));
        Assert.Equal(2, line.RootElement.GetProperty("args").GetProperty("set").GetProperty("of").GetInt32());
    }
}
