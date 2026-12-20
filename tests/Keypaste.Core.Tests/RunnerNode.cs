using System.Text;
using System.Text.Json.Nodes;
using Keypaste.Core.Launch;
using Keypaste.Core.Processes;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The runner's real <c>node</c>, which the launch tests start a tool's script with.</summary>
internal static class RunnerNode
{
    /// <summary>Arguments a shell would reinterpret, which must reach the script as they are.</summary>
    public static readonly string[] Awkward = ["&", "\"", "%PATH%", "^", "!x!", "two words", @"trailing\", string.Empty, "$HOME", "'"];

    /// <summary>A script that prints the arguments after its own path as a JSON array.</summary>
    public const string Printer = "#!/usr/bin/env node\nprocess.stdout.write(JSON.stringify(process.argv.slice(2)));\n";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan _firstStart = TimeSpan.FromMinutes(5);

    private static readonly Lock _gate = new();

    private static string? _started;

    /// <summary>The <c>node</c> on this process's <c>PATH</c>, started once already; a skip without one, except on CI, where it fails.</summary>
    public static string Find()
    {
        if (RunProgram.TryResolve(
                "node",
                Path.GetTempPath(),
                Environment.GetEnvironmentVariable("PATH"),
                Environment.GetEnvironmentVariable("PATHEXT"),
                out var node,
                out _)
            && (!OperatingSystem.IsWindows() || node.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
        {
            StartOnce(node);
            return node;
        }

        Assert.False(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "the runner has no node.exe on PATH, so this launch is not shown");
        Assert.Skip("no node on PATH");
        return string.Empty;
    }

    // --version exits before JavaScript starts, leaving its first startup cost to a timed launch on Windows.
    private static void StartOnce(string node)
    {
        lock (_gate)
        {
            if (_started == node)
            {
                return;
            }

            var startup = new SystemProcessRunner().Run(node, ["-e", "process.stdout.write('ready')"], stdin: null, new UTF8Encoding(false), _firstStart);
            Assert.True(startup.Succeeded, $"Node failed to start JavaScript (exit {startup.ExitCode}).");
            Assert.True(startup.StandardOutput == "ready", "Node did not write the JavaScript startup marker.");
            _started = node;
        }
    }

    /// <summary>The arguments a printer received.</summary>
    public static string[] Printed(ProcessResult result)
    {
        Assert.True(result.Succeeded, $"exit {result.ExitCode}: {result.StandardError}");

        return [.. JsonNode.Parse(result.StandardOutput)!.AsArray().Select(item => item!.GetValue<string>())];
    }
}
