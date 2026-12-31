using System.Text.Json;
using System.Text.Json.Nodes;

namespace Keypaste.FakeMcpClient;

/// <summary>
/// Answers <c>--version</c> and <c>mcp add</c>, <c>remove</c> and <c>list</c> for Claude Code and Devin,
/// keeping each one's servers in the file the test names.
/// </summary>
/// <remarks>
/// The process tests put it on PATH so the desktop's Connect registers with a client whose configuration
/// the test can read afterwards, and never with a real one. It refuses to run without the variable for
/// that tool, so finding it on PATH by accident changes nothing. Adding a name that
/// exists is refused and removing one that does not is refused, as Claude Code refuses them.
/// </remarks>
internal static class Program
{
    private static int Main(string[] args)
    {
        var devin = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "devin";
        var variable = devin ? "KEYPASTE_FAKE_DEVIN_CONFIG" : "KEYPASTE_FAKE_CLIENT_CONFIG";
        var path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(path))
        {
            Console.Error.WriteLine($"{variable} is unset; this stand-in client writes nowhere else");
            return 2;
        }

        var config = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : new JsonObject();
        var servers = config["mcpServers"] as JsonObject ?? [];
        config["mcpServers"] = servers;

        switch (Options(args, devin))
        {
            case ["--version"]:
                Console.Out.WriteLine(devin ? "0.0.0 (keypaste stand-in for Devin)" : "0.0.0 (keypaste stand-in for Claude Code)");
                return 0;

            case ["mcp", "add", var name, "--", var command, .. var rest]:
                if (servers.ContainsKey(name))
                {
                    Console.Error.WriteLine($"MCP server {name} already exists in user config");
                    return 1;
                }

                servers[name] = new JsonObject { ["command"] = command, ["args"] = new JsonArray([.. rest.Select(arg => (JsonNode)arg)]) };
                break;

            case ["mcp", "remove", var name]:
                if (!servers.Remove(name))
                {
                    Console.Error.WriteLine($"No MCP server found with name: {name}");
                    return 1;
                }

                break;

            case ["mcp", "list"]:
                if (servers.Count == 0)
                {
                    Console.Out.WriteLine("No MCP servers configured.");
                }

                foreach (var (name, server) in servers)
                {
                    var line = new[] { (string)server!["command"]! }.Concat(server["args"]!.AsArray().Select(arg => (string)arg!));
                    Console.Out.WriteLine($"{name}: {string.Join(' ', line)}");
                }

                return 0;

            default:
                Console.Error.WriteLine($"the stand-in does not understand: {string.Join(' ', args)}");
                return 2;
        }

        File.WriteAllText(path, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    /// <summary>The arguments without the tool's scope and transport flags.</summary>
    private static string[] Options(string[] args, bool devin)
    {
        if (devin)
        {
            return args is ["mcp", var verb, "-s", "user", .. var rest] ? ["mcp", verb, .. rest] : args;
        }

        var separator = Array.IndexOf(args, "--");
        var flags = separator < 0 ? args : args[..separator];
        List<string> kept = [];

        for (var i = 0; i < flags.Length; i++)
        {
            if (flags[i] is "--scope" or "--transport" && i + 1 < flags.Length)
            {
                i++;
                continue;
            }

            kept.Add(flags[i]);
        }

        return separator < 0 ? [.. kept] : [.. kept, .. args[separator..]];
    }
}
