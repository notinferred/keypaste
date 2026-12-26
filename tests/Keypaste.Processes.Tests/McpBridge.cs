using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>The built <c>keypaste mcp</c>, spoken to over its standard input and output as an MCP client does.</summary>
internal sealed class McpBridge : IDisposable
{
    private readonly RunningProcess _bridge;
    private int _next = 1;

    private McpBridge(RunningProcess bridge) => _bridge = bridge;

    internal RunningProcess Process => _bridge;

    /// <summary>Starts the bridge for <paramref name="vault"/>, else <paramref name="workspace"/>'s vault, exposing <paramref name="exposure"/>, and initializes it.</summary>
    /// <remarks>A null <paramref name="exposure"/> passes none, leaving what the agent sees to the owner's rules; a null <paramref name="label"/> starts a bridge without a name.</remarks>
    internal static McpBridge Start(Workspace workspace, string? exposure = "env/**", string? label = "ci-probe", string? vault = null, params string[] options)
    {
        string[] expose = exposure is null ? [] : ["--expose", exposure];
        string[] name = label is null ? [] : ["--client-label", label];
        return Initialized(RunningProcess.Start(
            Built.Keypaste,
            workspace.Environment,
            ["mcp", "--vault", vault ?? workspace.Vault, .. expose, "--audit-log", workspace.BridgeLog, .. name, .. options]));
    }

    /// <summary>Initializes a bridge started some other way than <see cref="Start"/> does.</summary>
    internal static McpBridge Initialized(RunningProcess started)
    {
        var bridge = new McpBridge(started);
        bridge.Ask("initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-11-25",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "ci-probe", ["version"] = "1.0.0" },
        });
        bridge._bridge.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        return bridge;
    }

    /// <summary>Calls a tool and waits for its reply.</summary>
    internal JsonElement Call(string tool, JsonObject? arguments = null) => Reply(Send(tool, arguments));

    /// <summary>Calls a tool without waiting, for a reply a person or a lock decides.</summary>
    /// <returns>The call's id, for <see cref="Reply"/>.</returns>
    internal int Send(string tool, JsonObject? arguments = null) =>
        Request("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? new JsonObject() });

    /// <summary>Waits for the reply to the call <paramref name="id"/>.</summary>
    internal JsonElement Reply(int id)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < RunningProcess.Wait)
        {
            if (Answered(id) is { } reply)
            {
                return reply;
            }

            Thread.Sleep(50);
        }

        Assert.Fail($"keypaste mcp gave no reply to {id}:\n{string.Join('\n', _bridge.Output)}\n{string.Join('\n', _bridge.Error)}");
        return default;
    }

    /// <summary>The reply to the call <paramref name="id"/>, or null while none has come.</summary>
    internal JsonElement? Answered(int id)
    {
        foreach (var line in _bridge.Output)
        {
            if (line.StartsWith('{') && JsonElement.Parse(line) is { } reply
                && reply.TryGetProperty("id", out var answered) && answered.GetInt32() == id)
            {
                return reply.Clone();
            }
        }

        return null;
    }

    /// <summary>Tells the bridge the client gave up on the call <paramref name="id"/>, as MCP's cancellation does.</summary>
    internal void Cancel(int id) =>
        _bridge.Send(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "notifications/cancelled",
            ["params"] = new JsonObject { ["requestId"] = id, ["reason"] = "the client gave up" },
        }.ToJsonString());

    /// <summary>Whether a tool call's reply is an error, which no released value is part of.</summary>
    /// <summary>The words an answer gives the agent, which are its only content.</summary>
    internal static string Text(JsonElement reply) => reply.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

    internal static bool IsError(JsonElement reply) => reply.GetProperty("result").GetProperty("isError").GetBoolean();

    /// <summary>Closes the client's side and waits for the bridge to exit.</summary>
    internal int Close()
    {
        _bridge.CloseInput();
        return _bridge.WaitForExit();
    }

    public void Dispose() => _bridge.Dispose();

    private JsonElement Ask(string method, JsonObject parameters) => Reply(Request(method, parameters));

    private int Request(string method, JsonObject parameters)
    {
        var id = _next++;
        _bridge.Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString());
        return id;
    }
}
