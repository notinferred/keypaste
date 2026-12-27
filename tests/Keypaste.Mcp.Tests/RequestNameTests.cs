using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// The name a request gives its client reaches the owner and the log with that request alone, over a real client and pipe, and the
/// label the person's settings go by stays the setup line's whatever the client calls itself.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RequestNameTests
{
    // As the specification writes it, so a change to the bridge's own constant is caught.
    private const string _key = "io.modelcontextprotocol/clientInfo";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_request_is_put_to_the_owner_under_the_name_it_carries_and_one_label()
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        await AskAsync(client, Named("first-tool", "1.0"));
        await AskAsync(client, Named("second-tool", "2.0"));
        await AskAsync(client, meta: null);

        // The approver keeps what it received in no order.
        Assert.Equal(
            new (string?, string?)[] { ("first-tool", "1.0"), ("second-tool", "2.0"), (McpHarness.ClientName, McpHarness.ClientVersion) }.Order(),
            harness.Approver.Received.Select(asked => (asked.ClientName, asked.ClientVersion)).Order());
        Assert.All(harness.Approver.Received, asked => Assert.Equal(McpHarness.ClientLabel, asked.ClientLabel));
    }

    /// <summary>A lookup carries no name of its own, so the owner logs it under the one its attachment says, which is the call's.</summary>
    [Fact]
    public async Task A_lookup_attaches_under_the_name_it_carries()
    {
        await using var approver = new FakeApprover();
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.Start();
        await using var harness = new McpHarness(approver.PipeName);
        var client = await harness.StartAsync();

        var before = approver.Attached.Count;
        await CallAsync(client, ToolText.FindToolName, [], Named("first-tool", "1.0"));
        await CallAsync(client, ToolText.FindToolName, [], Named("second-tool", "2.0"));
        await CallAsync(client, ToolText.FindToolName, [], meta: null);

        Assert.Equal(
            [("first-tool", "1.0", McpHarness.ClientLabel), ("second-tool", "2.0", McpHarness.ClientLabel), (McpHarness.ClientName, McpHarness.ClientVersion, McpHarness.ClientLabel)],
            approver.Attached.Skip(before).Select(attach => (attach.Client?.Name, attach.Client?.Version, attach.Client?.Label)));
    }

    [Fact]
    public async Task A_request_the_bridge_refuses_itself_is_logged_under_the_name_it_carries()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        await AskAsync(client, Named("first\u202e-tool", "1.0"));

        using var line = JsonDocument.Parse(Assert.Single(harness.AuditLines()));
        var logged = line.RootElement.GetProperty("client");
        Assert.Equal((AuditClient.Of(AuditActor.Agent, "first\u202e-tool", null, null).Name, McpHarness.ClientLabel), (logged.GetProperty("name").GetString(), logged.GetProperty("label").GetString()));
        Assert.DoesNotContain("\u202e", harness.AuditText, StringComparison.Ordinal);
    }

    /// <summary>What isn't a name and a version names nobody, so the call goes by the handshake's name as one that gives none does.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("\"first-tool\"")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"name":"first-tool"}""")]
    [InlineData("""{"name":"  ","version":"1.0"}""")]
    [InlineData("""{"name":7,"version":"1.0"}""")]
    public async Task A_malformed_name_leaves_the_handshakes(string info)
    {
        await using var harness = new McpHarness();
        harness.Approver.StartApproving();
        var client = await harness.StartAsync();

        await AskAsync(client, new JsonObject { [_key] = JsonNode.Parse(info) });

        Assert.Equal(McpHarness.ClientName, Assert.Single(harness.Approver.Received).ClientName);
    }

    /// <summary>
    /// Metadata nobody can read, or a name with nothing to show, leaves the request the connection's name, and a request for a value its
    /// line. Written as bytes, since a client's own serializer would mend them.
    /// </summary>
    [Theory]
    [InlineData("""{"io.modelcontextprotocol/clientInfo":{"name":"first","name":"second","version":"1"}}""")]
    [InlineData("""{"io.modelcontextprotocol/clientInfo":{"name":"first","version":"1"},"io.modelcontextprotocol/clientInfo":{"name":"second","version":"1"}}""")]
    [InlineData("""{"io.modelcontextprotocol/clientInfo":{"name":"\ud800","version":"1"}}""")]
    [InlineData("""{"io.modelcontextprotocol/clientInfo":{"name":"\u202e","version":"1"}}""")]
    [InlineData("""{"io.modelcontextprotocol/clientInfo":{"\ud800":"x","name":"first","version":"1"}}""")]
    [InlineData("""{"progressToken":1,"progressToken":2}""")]
    [InlineData("5")]
    public async Task A_name_that_cant_be_read_leaves_the_connections_and_one_line(string meta)
    {
        await using var harness = new McpHarness();

        var reply = await RawAsync(harness, ToolText.AskToolName, meta);

        Assert.False(reply.TryGetProperty("error", out var error), error.ToString());
        using var line = JsonDocument.Parse(Assert.Single(harness.AuditLines()));
        Assert.Equal("test-client", line.RootElement.GetProperty("client").GetProperty("name").GetString());

        // A lookup is the owner's to log, under the name its attachment says.
        await using var approver = new FakeApprover();
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.Start();
        await using var looking = new McpHarness(approver.PipeName);

        var found = await RawAsync(looking, ToolText.FindToolName, meta);

        Assert.False(found.TryGetProperty("error", out error), error.ToString());
        Assert.Equal("test-client", approver.Attached.Last().Client?.Name);
    }

    /// <summary>A name with half a character in it can't be read, and one that only spells such an escape can.</summary>
    [Theory]
    [InlineData("""first\ud800""", "test-client")]
    [InlineData("""first \ud83d\ude80 tool \\ud800""", "first \U0001F680 tool ud800")]
    public async Task Only_a_name_that_reads_whole_is_the_requests_own(string sent, string logged)
    {
        await using var harness = new McpHarness();

        await RawAsync(harness, ToolText.AskToolName, """{"io.modelcontextprotocol/clientInfo":{"name":"NAME","version":"1"}}""".Replace("NAME", sent, StringComparison.Ordinal));

        using var line = JsonDocument.Parse(Assert.Single(harness.AuditLines()));
        Assert.Equal(logged, line.RootElement.GetProperty("client").GetProperty("name").GetString());
    }

    /// <summary>
    /// What a call asks for is never mended: one that can't be read whole, or says one thing twice, is refused with its line, and nothing of
    /// it reaches the vault's owner.
    /// </summary>
    [Theory]
    [InlineData("save", """{"item":"work/github","field":"password","reason":"rotate","value":"a\ud800b"}""", "")]
    [InlineData("save", """{"item":"work/github","field":"password","reason":"ro\udc00tate","value":"new"}""", "")]
    [InlineData("save", """{"item":"work/github","field":"password","reason":"rotate","value":"one","value":"two"}""", "")]
    [InlineData("ask", """{"ids":["env/dev/STRIPE_KEY#password\ud800"],"reason":"deploy"}""", "")]
    [InlineData("ask", """{"ids":["env/dev/STRIPE_KEY#password"],"reason":"deploy","\ud800":1}""", "")]
    [InlineData("ask", """["env/dev/STRIPE_KEY#password"]""", "")]
    [InlineData("ask", "7", "")]
    [InlineData("ask", """{"ids":["env/dev/STRIPE_KEY#password"],"reason":"deploy"}""", ""","more":1,"more":2""")]
    [InlineData("ask", """{"ids":["env/dev/STRIPE_KEY#password"],"reason":"deploy"}""", ""","more":"\ud800" """)]
    [InlineData("ask", """{"ids":["env/dev/STRIPE_KEY#password"],"reason":"deploy"}""", ""","arguments":{"ids":["env/dev/OTHER#password"],"reason":"deploy"}""")]
    [InlineData("run", """{"command":["npm","test\ud800"],"directory":"/tmp","project":"acme","reason":"test"}""", "")]
    [InlineData("change", """{"id":"work/github","do":"delete","reason":"unused\ud800"}""", "")]
    [InlineData("find", """{"text":"STRIPE","\ud800":1}""", "")]
    [InlineData("find", """{"text":"STRIPE\ud800"}""", "")]
    [InlineData("find", """{"text":"STRIPE","text":"GITHUB"}""", "")]
    [InlineData("find", """["STRIPE"]""", "")]
    public async Task A_call_that_cant_be_read_is_refused_with_its_line(string tool, string arguments, string beside)
    {
        await using var approver = new FakeApprover();
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.StartApproving();
        await using var harness = new McpHarness(approver.PipeName);

        var reply = await RawAsync(harness, tool, "{}", arguments, beside);

        Assert.True(reply.TryGetProperty("result", out var result), reply.ToString());
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal("Nobody was asked: arguments can't be read.", result.GetProperty("content")[0].GetProperty("text").GetString());
        using var line = JsonDocument.Parse(Assert.Single(harness.AuditLines()));
        Assert.Equal(("denied", "invalid-request"), (line.RootElement.GetProperty("decision").GetString(), line.RootElement.GetProperty("method").GetString()));
        Assert.Empty(approver.Received);
        Assert.Empty(approver.SavesReceived);
        Assert.Empty(approver.ChangesReceived);
        Assert.Empty(approver.SearchesReceived);
        Assert.Empty(approver.ListingsReceived);
    }

    /// <summary>The refusal's line has what could be read, so it says what was asked.</summary>
    [Fact]
    public async Task The_line_of_a_call_that_cant_be_read_has_the_rest_of_it()
    {
        await using var harness = new McpHarness();

        await RawAsync(harness, ToolText.SaveToolName, "{}", """{"item":"work/github","field":"password","reason":"rotate","value":"a\ud800b"}""");

        Assert.Contains("github", harness.AuditText, StringComparison.Ordinal);
        Assert.Contains("rotate", harness.AuditText, StringComparison.Ordinal);
    }

    private static async Task<JsonElement> RawAsync(McpHarness harness, string tool, string meta, string? arguments = null, string beside = "")
    {
        var channels = harness.Serve();
        using StreamReader replies = new(channels.ClientReads, leaveOpen: true);
        arguments ??= tool == ToolText.AskToolName ? """{"ids":["env/dev/STRIPE_KEY#password"],"reason":"deploy"}""" : "{}";
        await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test-client","version":"9.9.9"}}}""");
        await replies.ReadLineAsync(Token);
        await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await SendAsync($$$"""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}},"_meta":{{{meta}}}{{{beside}}} }}""");

        while (true)
        {
            var line = await replies.ReadLineAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Token);
            using var reply = JsonDocument.Parse(Assert.IsType<string>(line));

            if (reply.RootElement.TryGetProperty("id", out var id) && id.GetInt32() == 2)
            {
                return reply.RootElement.Clone();
            }
        }

        async Task SendAsync(string message)
        {
            await channels.ClientWrites.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"), Token);
            await channels.ClientWrites.FlushAsync(Token);
        }
    }

    private static JsonObject Named(string name, string version) => new() { [_key] = new JsonObject { ["name"] = name, ["version"] = version } };

    private static Task<JsonRpcResponse> AskAsync(McpClient client, JsonObject? meta) =>
        CallAsync(client, ToolText.AskToolName, new() { ["ids"] = new JsonArray("env/dev/STRIPE_KEY#password"), ["reason"] = "deploy" }, meta);

    private static Task<JsonRpcResponse> CallAsync(McpClient client, string tool, JsonObject arguments, JsonObject? meta)
    {
        JsonObject call = new() { ["name"] = tool, ["arguments"] = arguments };

        if (meta is not null)
        {
            call["_meta"] = meta;
        }

        return client.SendRequestAsync(new JsonRpcRequest { Method = RequestMethods.ToolsCall, Params = call }, Token);
    }
}
