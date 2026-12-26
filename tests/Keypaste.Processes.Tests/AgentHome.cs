using System.Text.Json;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>A person's computer with a vault, a project folder and an AI tool that isn't connected yet, deleted with the test.</summary>
internal sealed class AgentHome : IDisposable
{
    private readonly Workspace _workspace = new();

    internal AgentHome()
    {
        var user = Path.Combine(Root, "user");
        ToolSettings = Path.Combine(user, ".claude.json");
        Project = Path.Combine(Root, "acme-shop");
        Directory.CreateDirectory(user);
        Directory.CreateDirectory(Project);
        _workspace.Also["HOME"] = user;
        _workspace.Also["USERPROFILE"] = user;
        _workspace.Also["KEYPASTE_FAKE_CLIENT_CONFIG"] = ToolSettings;
        _workspace.Also["KEYPASTE_VAULT"] = "";
        _workspace.Also["PATH"] = string.Join(Path.PathSeparator, Path.GetDirectoryName(Built.FakeClaude), Path.GetDirectoryName(Built.Keypaste), System.Environment.GetEnvironmentVariable("PATH"));
    }

    private string Root => Path.GetDirectoryName(_workspace.Vault)!;

    internal string Vault => _workspace.Vault;

    /// <summary>The folder the agent works in.</summary>
    internal string Project { get; }

    /// <summary>Where the AI tool keeps the servers it starts.</summary>
    internal string ToolSettings { get; }

    internal Dictionary<string, string> Environment => _workspace.Environment;

    /// <summary>What keypaste logged under this home.</summary>
    internal string Log => Workspace.Text(_workspace.OwnerLog);

    internal IReadOnlyList<JsonElement> LogLines => Workspace.Lines(_workspace.OwnerLog);

    /// <summary>Gives a project's environment a key, as the person does before any agent asks.</summary>
    internal void Set(string project, string assignment, params string[] options) =>
        _workspace.Keypaste("project", Workspace.Master, null, ["set", project, assignment, .. options, "--vault", Vault]);

    /// <summary>What the AI tool starts for keypaste, as connecting left it in the tool's own settings.</summary>
    internal (string Program, string[] Arguments) Registered()
    {
        Assert.True(File.Exists(ToolSettings), "connecting wrote nothing in the AI tool's settings");
        var server = JsonElement.Parse(File.ReadAllText(ToolSettings)).GetProperty("mcpServers").GetProperty("keypaste");
        return (server.GetProperty("command").GetString()!, [.. server.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!)]);
    }

    public void Dispose() => _workspace.Dispose();
}
