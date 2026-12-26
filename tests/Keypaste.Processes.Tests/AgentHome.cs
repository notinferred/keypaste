using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>A person's computer with a vault, a project folder and AI tools that aren't connected yet, deleted with the test.</summary>
internal sealed class AgentHome : IDisposable
{
    private readonly Workspace _workspace = new();
    private readonly string _claudeSettings;
    private readonly string _cursorSettings;

    internal AgentHome()
    {
        var user = Path.Combine(Root, "user");
        _claudeSettings = Path.Combine(user, ".claude.json");
        _cursorSettings = Path.Combine(user, ".cursor", "mcp.json");
        Project = Path.Combine(Root, "acme-shop");
        Directory.CreateDirectory(Path.GetDirectoryName(_cursorSettings)!);
        Directory.CreateDirectory(Project);
        _workspace.Also["HOME"] = user;
        _workspace.Also["USERPROFILE"] = user;
        _workspace.Also["KEYPASTE_FAKE_CLIENT_CONFIG"] = _claudeSettings;
        _workspace.Also["KEYPASTE_VAULT"] = "";
        _workspace.Also["PATH"] = string.Join(Path.PathSeparator, Path.GetDirectoryName(Built.FakeClaude), Path.GetDirectoryName(Built.Keypaste), System.Environment.GetEnvironmentVariable("PATH"));
    }

    private string Root => Path.GetDirectoryName(_workspace.Vault)!;

    internal string Vault => _workspace.Vault;

    /// <summary>The folder the agent works in.</summary>
    internal string Project { get; }

    internal Dictionary<string, string> Environment => _workspace.Environment;

    /// <summary>What keypaste logged under this home.</summary>
    internal string Log => Workspace.Text(_workspace.OwnerLog);

    /// <summary>What was asked and how it was decided, a line for each, for a failure to quote.</summary>
    internal string Decisions => string.Join('\n', Workspace.Lines(_workspace.OwnerLog).Select(line => $"{line.GetProperty("tool")} {line.GetProperty("decision")} {line.GetProperty("method")}: {line.GetProperty("reason")}"));

    /// <summary>Gives a project's environment a key, as the person does before any agent asks.</summary>
    internal void Set(string project, string assignment, params string[] options) =>
        _workspace.Keypaste("project", Workspace.Master, null, ["set", project, assignment, .. options, "--vault", Vault]);

    /// <summary>Changes the vault before the app opens it, for what no command of keypaste's writes.</summary>
    internal void Seed(Action<Vault> change)
    {
        using var vault = ClaimedVault.Open(Vault, Workspace.Master);
        change(vault);
        vault.Save();
    }

    /// <summary>What an AI tool starts for keypaste, as connecting left it in the tool's own settings.</summary>
    internal (string Program, string[] Arguments) Registered(string tool)
    {
        var settings = tool == "cursor" ? _cursorSettings : _claudeSettings;
        Assert.True(File.Exists(settings), $"connecting wrote nothing in {tool}'s settings");
        var server = JsonElement.Parse(File.ReadAllText(settings)).GetProperty("mcpServers").GetProperty("keypaste");
        return (server.GetProperty("command").GetString()!, [.. server.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!)]);
    }

    public void Dispose() => _workspace.Dispose();
}
