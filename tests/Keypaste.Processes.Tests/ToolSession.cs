using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Keypaste.Mcp.Tests;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>One session of an AI tool: the server its settings name, started and spoken to through the protocol's own client.</summary>
internal sealed class ToolSession : IAsyncDisposable
{
    private readonly Process _server;
    private readonly AgentHome _home;
    private readonly Pipe _heard = new();
    private readonly TeeStream _wire;
    private readonly StringBuilder _errors = new();
    private McpClient? _client;

    private ToolSession(Process server, AgentHome home)
    {
        (_server, _home) = (server, home);
        _wire = new TeeStream(_heard.Writer.AsStream());
        server.ErrorDataReceived += (_, line) =>
        {
            lock (_errors)
            {
                _errors.AppendLine(line.Data);
            }
        };
        server.BeginErrorReadLine();
        _ = PumpAsync();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<ToolSession> StartAsync(AgentHome home, string tool = "claude-code")
    {
        var (program, arguments) = home.Registered(tool);
        var start = new ProcessStartInfo(program, arguments)
        {
            WorkingDirectory = home.Project,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var (name, value) in home.Environment)
        {
            start.Environment[name] = value;
        }

        var session = new ToolSession(Process.Start(start)!, home);
        session._client = await McpClient.CreateAsync(
            new StreamClientTransport(session._server.StandardInput.BaseStream, session._heard.Reader.AsStream()),
            new McpClientOptions { ClientInfo = new Implementation { Name = tool, Version = "1.0.0" } },
            cancellationToken: Token);
        return session;
    }

    private async Task PumpAsync()
    {
        await _server.StandardOutput.BaseStream.CopyToAsync(_wire, CancellationToken.None);
        await _heard.Writer.CompleteAsync();
    }

    internal McpClient Client => _client ?? throw new InvalidOperationException("the session has not started");

    /// <summary>Every byte the server wrote to the tool, and its standard error.</summary>
    internal string Heard
    {
        get
        {
            lock (_errors)
            {
                return Encoding.UTF8.GetString(_wire.Written) + _errors;
            }
        }
    }

    internal Task<ToolAnswer> FindAsync(string project) => CallAsync("find", new() { ["project"] = project });

    internal Task<ToolAnswer> AskAsync(string id, string reason, bool waits = true) =>
        CallAsync("ask", new() { ["ids"] = new[] { id }, ["reason"] = reason, ["wait"] = waits });

    /// <summary>Runs a shell line with a project's keys, all of them unless <paramref name="keys"/> names some.</summary>
    internal Task<ToolAnswer> RunAsync(string directory, string project, string line, string reason, string[]? keys = null, string environment = "dev", bool waits = true)
    {
        Dictionary<string, object?> arguments = new()
        {
            ["command"] = new[] { "sh", "-c", line },
            ["directory"] = directory,
            ["project"] = project,
            ["environment"] = environment,
            ["reason"] = reason,
            ["wait"] = waits,
        };

        if (keys is not null)
        {
            arguments["keys"] = keys;
        }

        return CallAsync("run", arguments);
    }

    internal async Task<ToolAnswer> CallAsync(string tool, Dictionary<string, object?> arguments)
    {
        var result = await Client.CallToolAsync(tool, arguments, cancellationToken: Token);
        return new ToolAnswer(string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text)), result.IsError == true, () => _home.Decisions);
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();

        // Closing its input is how a tool ends its server; one that stays is ended with the test.
        _server.StandardInput.Close();

        if (!_server.WaitForExit(RunningProcess.Wait))
        {
            _server.Kill(entireProcessTree: true);
        }

        await _wire.DisposeAsync();
        _server.Dispose();
    }
}

/// <summary>What the tool was answered, with keypaste's log for a failure to quote, since a refusal's words name no cause.</summary>
internal sealed record ToolAnswer(string Text, bool IsError, Func<string> Log)
{
    /// <summary>The answer's first line, which is JSON when something was given or found.</summary>
    internal JsonElement Json => JsonElement.Parse(Text.Split('\n', 2)[0]);

    /// <summary>Holds the answer to saying <paramref name="words"/>.</summary>
    internal void Says(string words) => Assert.True(Text.Contains(words, StringComparison.Ordinal), $"the agent should be told '{words}' and is told:\n{Text}\n{Log()}");

    /// <summary>What an allowed run ended with and printed.</summary>
    internal RunAnswer Ran
    {
        get
        {
            Assert.True(!IsError && Text.StartsWith('{'), $"the run gave no result: {Text}\n{Log()}");
            return RunAnswer.Read(Text);
        }
    }
}
