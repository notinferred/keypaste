using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Clients;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the connection check sends a bridge, and what it keeps of the answers.
/// </summary>
/// <remarks>
/// A scripted bridge over in-memory pipes, and a silent one over real anonymous pipes for the
/// deadlines and an exit. That the check speaks what the real server accepts is
/// <c>ConnectionCheckTests</c> in the bridge's own tests; these cover the order, the timeouts and
/// what happens to a released value.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class McpConnectionCheckTests
{
    private const string _secret = "s3cr3t-value-the-check-must-never-keep";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task It_introduces_itself_before_looking_and_asks_for_the_chosen_items_field_with_its_fixed_reason()
    {
        await using var bridge = new ScriptedBridge();
        await using var check = bridge.Check();

        var listing = await check.ListAsync(Token);
        Assert.Null(listing.Problem);
        Assert.Equal([new McpListedEntry("k2_first#password", "env/ci/DEPLOY_KEY", "password"), new McpListedEntry("k2_second#OTHER_TOKEN", "env/ci/OTHER", "OTHER_TOKEN")], listing.Entries);

        await check.RequestAsync(listing.Entries[1], Token);

        Assert.Equal(["initialize", "notifications/initialized", "tools/call", "tools/call"], bridge.Methods);
        var hello = bridge.Received[0]["params"]!;
        Assert.Equal(McpConnectionCheck.ClientName, (string?)hello["clientInfo"]!["name"]);

        var request = bridge.Received[3]["params"]!;
        Assert.Equal("ask", (string?)request["name"]);
        Assert.Equal(["k2_second#OTHER_TOKEN"], request["arguments"]!["ids"]!.AsArray().Select(id => (string?)id));
        Assert.Equal(McpConnectionCheck.Reason, (string?)request["arguments"]!["reason"]);
    }

    [Fact]
    public async Task A_grant_is_reported_without_its_value()
    {
        await using var bridge = new ScriptedBridge();
        await using var check = bridge.Check();

        var answer = await check.RequestAsync(Listed(await check.ListAsync(Token))[0], Token);

        Assert.Equal(McpCheckOutcome.Granted, answer.Outcome);
        Assert.DoesNotContain(_secret, answer.ToString(), StringComparison.Ordinal);
        Assert.Contains(_secret, bridge.Sent, StringComparison.Ordinal);
    }

    /// <summary>What an AI tool sees by default is projects, whose keys aren't items of their own.</summary>
    [Fact]
    public async Task A_vault_showing_only_projects_is_checked_with_a_projects_key()
    {
        await using var bridge = new ScriptedBridge { OnlyProjects = true };
        await using var check = bridge.Check();

        var entry = Assert.Single(Listed(await check.ListAsync(Token)));

        Assert.Equal(new McpListedEntry("kp://acme/dev/DEPLOY_KEY", "acme/dev/DEPLOY_KEY", "DEPLOY_KEY"), entry);
    }

    /// <summary>A bridge that doesn't say a request was allowed isn't taken to have given anything.</summary>
    [Fact]
    public async Task An_answer_that_does_not_say_what_it_is_is_neither_a_grant_nor_read()
    {
        await using var bridge = new ScriptedBridge { Unmarked = true };
        await using var check = bridge.Check();

        var answer = await check.RequestAsync(Listed(await check.ListAsync(Token))[0], Token);

        Assert.Equal(McpCheckOutcome.Failed, answer.Outcome);
        Assert.DoesNotContain(_secret, answer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_denial_is_reported_in_the_bridges_words()
    {
        await using var bridge = new ScriptedBridge { Deny = true };
        await using var check = bridge.Check();

        var answer = await check.RequestAsync(Listed(await check.ListAsync(Token))[0], Token);

        Assert.Equal(McpCheckOutcome.Denied, answer.Outcome);
        Assert.Equal("The person denied this request.", answer.Said);
    }

    [Fact]
    public async Task A_refused_listing_says_why_and_lists_nothing()
    {
        await using var bridge = new ScriptedBridge { RefuseListing = true };
        await using var check = bridge.Check();

        var listing = await check.ListAsync(Token);

        Assert.Empty(listing.Entries);
        Assert.Equal("keypaste: nothing holds this vault unlocked.", listing.Problem);
    }

    [Fact]
    public async Task A_bridge_that_exits_before_answering_is_a_failure_not_a_denial()
    {
        await using var bridge = new ScriptedBridge { ExitOnRequest = true };
        await using var check = bridge.Check();

        var answer = await check.RequestAsync(Listed(await check.ListAsync(Token))[0], Token);

        Assert.Equal(McpCheckOutcome.Failed, answer.Outcome);
        Assert.Equal("keypaste mcp exited without answering", answer.Said);
    }

    [Fact]
    public async Task A_listing_nobody_answers_fails_at_the_step_timeout_and_a_closed_pipe_is_an_exit()
    {
        var clock = new ManualClock();
        using var bridge = new SilentBridge(clock, McpConnectionCheck.StepTimeout);
        await using var check = new McpConnectionCheck(bridge.ToBridge, bridge.FromBridge, clock);

        var listing = await bridge.Watch(check.ListAsync(Token));

        Assert.Equal("initialize", bridge.Method);
        Assert.True(bridge.PendingAtTheLastSecond);
        Assert.Empty(listing.Entries);
        Assert.Equal("keypaste mcp did not answer within 10 seconds", listing.Problem);

        bridge.Exit();

        Assert.Equal("keypaste mcp exited without answering", (await check.ListAsync(Token)).Problem);
    }

    [Fact]
    public async Task A_request_nobody_answers_fails_at_its_deadline()
    {
        var clock = new ManualClock();
        using var bridge = new SilentBridge(clock, McpConnectionCheck.RequestTimeout);
        await using var check = new McpConnectionCheck(bridge.ToBridge, bridge.FromBridge, clock);

        var answer = await bridge.Watch(check.RequestAsync(new McpListedEntry("k2_first#password", "env/ci/DEPLOY_KEY", "password"), Token));

        Assert.Equal("tools/call", bridge.Method);
        Assert.True(bridge.PendingAtTheLastSecond);
        Assert.Equal(McpCheckOutcome.Failed, answer.Outcome);
        Assert.Equal("no answer within 60 seconds", answer.Said);
    }

    [Fact]
    public async Task Notifications_before_the_answer_are_passed_over()
    {
        await using var bridge = new ScriptedBridge { NotifyFirst = true };
        await using var check = bridge.Check();

        Assert.Equal(2, Listed(await check.ListAsync(Token)).Count);
    }

    [Fact]
    public async Task The_scripted_bridge_answers_within_the_checks_own_call()
    {
        await using var bridge = new ScriptedBridge();
        await using var check = bridge.Check();

        var listing = check.ListAsync(Token);

        Assert.True(listing.IsCompleted, "the scripted listing did not finish inside ListAsync");
        Assert.Equal(2, Listed(await listing).Count);
    }

    private static IReadOnlyList<McpListedEntry> Listed(McpCheckListing listing)
    {
        Assert.Null(listing.Problem);
        return listing.Entries;
    }

    /// <summary>A bridge that answers from a script, inside the write that reaches it.</summary>
    private sealed class ScriptedBridge : IAsyncDisposable
    {
        private readonly ScriptedBridgeChannels _channels = new();
        private readonly StringBuilder _sent = new();
        private readonly Task _serving;

        internal ScriptedBridge()
        {
            _serving = ServeAsync();
        }

        internal bool Deny { get; init; }

        internal bool RefuseListing { get; init; }

        internal bool OnlyProjects { get; init; }

        /// <summary>Whether the answer to a request doesn't say what it is.</summary>
        internal bool Unmarked { get; init; }

        internal bool ExitOnRequest { get; init; }

        internal bool NotifyFirst { get; init; }

        internal List<JsonNode> Received { get; } = [];

        internal List<string?> Methods => [.. Received.Select(message => (string?)message["method"])];

        internal string Sent
        {
            get
            {
                lock (_sent)
                {
                    return _sent.ToString();
                }
            }
        }

        internal McpConnectionCheck Check(TimeProvider? clock = null) => _channels.Check(clock);

        private async Task ServeAsync()
        {
            using var reader = new StreamReader(_channels.BridgeReads, new UTF8Encoding(false));
            await using var writer = new StreamWriter(_channels.BridgeWrites, new UTF8Encoding(false)) { AutoFlush = true };

            while (await reader.ReadLineAsync() is { } line)
            {
                var message = JsonNode.Parse(line)!;
                Received.Add(message);

                if (message["id"] is not { } id)
                {
                    continue;
                }

                var tool = (string?)message["params"]?["name"];
                if (tool == "ask" && ExitOnRequest)
                {
                    return;
                }

                if (NotifyFirst)
                {
                    await Send(writer, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/message", ["params"] = new JsonObject() });
                }

                await Send(writer, new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id.DeepClone(),
                    ["result"] = (string?)message["method"] == "initialize" ? new JsonObject() : Result(tool, (string?)message["params"]?["arguments"]?["project"]),
                });
            }
        }

        private JsonObject Result(string? tool, string? project) => tool switch
        {
            "find" when RefuseListing => Refusal("keypaste: nothing holds this vault unlocked.\nStart it."),
            "find" when OnlyProjects => Said(project is null
                ? """{"projects":[{"name":"acme","environments":["dev"]}],"items":[]}"""
                : """{"environments":[{"name":"dev","keys":["DEPLOY_KEY"],"without_value":["EMPTY"]}]}"""),
            "find" => Said(
                """
                {"projects":[],"items":[{"id":"k2_first","name":"env/ci/DEPLOY_KEY","fields":["username","password"]},{"id":"k2_second","name":"env/ci/OTHER","fields":["OTHER_TOKEN"]},{"id":"k2_empty","name":"env/ci/EMPTY","fields":[]}]}
                """),
            _ when Deny => Marked(Said("The person denied this request.\nDon't ask again."), "denied"),
            _ when Unmarked => Said($$$"""{"status":"allowed","values":{"password":"{{{_secret}}}"}}"""),
            _ => Marked(Said($$$"""{"status":"allowed","values":{"password":"{{{_secret}}}"}}"""), "allowed"),
        };

        private static JsonObject Said(string text) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };

        private static JsonObject Marked(JsonObject answer, string status)
        {
            answer["_meta"] = new JsonObject { [McpCheckStatus.Key] = status };
            return answer;
        }

        private static JsonObject Refusal(string text)
        {
            var refusal = Said(text);
            refusal["isError"] = true;
            return refusal;
        }

        private async Task Send(StreamWriter writer, JsonObject message)
        {
            var text = message.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
            lock (_sent)
            {
                _sent.AppendLine(text);
            }

            await writer.WriteLineAsync(text);
        }

        public async ValueTask DisposeAsync()
        {
            _channels.ToBridge.Dispose();
            await _serving.WaitAsync(TimeSpan.FromSeconds(10));
            _channels.Dispose();
        }
    }

    /// <summary>
    /// A bridge over real anonymous pipes that reads one request, closes its end and never answers. A
    /// dedicated thread reads it and moves the clock across the deadline, so no step waits for a
    /// thread-pool worker.
    /// </summary>
    private sealed class SilentBridge : IDisposable
    {
        private readonly AnonymousPipeServerStream _toBridge = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _fromBridge = new(PipeDirection.In);
        private readonly ManualResetEventSlim _watched = new();
        private readonly ManualClock _clock;
        private readonly TimeSpan _deadline;
        private Task? _pending;

        internal SilentBridge(ManualClock clock, TimeSpan deadline)
        {
            _clock = clock;
            _deadline = deadline;
            new Thread(Answer) { IsBackground = true, Name = "silent bridge" }.Start();
        }

        internal Stream ToBridge => _toBridge;

        internal Stream FromBridge => _fromBridge;

        internal string? Method { get; private set; }

        internal bool PendingAtTheLastSecond { get; private set; }

        internal Task<T> Watch<T>(Task<T> pending)
        {
            _pending = pending;
            _watched.Set();
            return pending;
        }

        /// <summary>Closes the end the bridge would have answered on, as a bridge process that exits does.</summary>
        internal void Exit() => _fromBridge.DisposeLocalCopyOfClientHandle();

        public void Dispose()
        {
            _toBridge.Dispose();
            _fromBridge.Dispose();
            _watched.Dispose();
        }

        private void Answer()
        {
            try
            {
                if (ReadRequest() is not { } line || !_watched.Wait(TimeSpan.FromSeconds(30)))
                {
                    return;
                }

                Method = (string?)JsonNode.Parse(line)!["method"];
                _clock.Advance(_deadline - TimeSpan.FromSeconds(1));
                PendingAtTheLastSecond = !_pending!.IsCompleted;
                _clock.Advance(TimeSpan.FromSeconds(1));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The test ended before a request arrived.
            }
        }

        private string? ReadRequest()
        {
            using var reads = new AnonymousPipeClientStream(PipeDirection.In, _toBridge.ClientSafePipeHandle);
            using var reader = new StreamReader(reads, new UTF8Encoding(false));
            return reader.ReadLine();
        }
    }
}
