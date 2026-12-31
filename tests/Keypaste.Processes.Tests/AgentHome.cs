using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Clients;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>A person's computer with a vault, a project folder and AI tools that aren't connected yet, deleted with the test.</summary>
internal sealed class AgentHome : IDisposable
{
    private readonly Workspace _workspace = new();
    private readonly McpClientMachine _machine;

    internal AgentHome()
    {
        var user = Path.Combine(Root, "user");
        Project = Path.Combine(Root, "acme-shop");
        Directory.CreateDirectory(Project);
        _workspace.Also["HOME"] = user;
        _workspace.Also["USERPROFILE"] = user;
        _workspace.Also["APPDATA"] = user;
        _workspace.Also["LOCALAPPDATA"] = user;
        _workspace.Also["KEYPASTE_VAULT"] = "";

        // Agents looks for every installed tool, including ones whose settings a variable moves outside the test home.
        foreach (var variable in new[] { "CLAUDE_CONFIG_DIR", "CODEX_HOME", "GEMINI_CLI_HOME", "XDG_CONFIG_HOME", "VSCODE_APPDATA", "VSCODE_PORTABLE" })
        {
            _workspace.Also[variable] = "";
        }

        _machine = McpClientMachine.From(_workspace.Also.GetValueOrDefault, McpClientMachine.CurrentPlatform);
        _workspace.Also["KEYPASTE_FAKE_CLIENT_CONFIG"] = McpConfigLocation.ClaudeCode.PathOn(_machine)!;
        _workspace.Also["KEYPASTE_FAKE_DEVIN_CONFIG"] = McpConfigLocation.Devin.PathOn(_machine)!;
        Directory.CreateDirectory(McpConfigLocation.Devin.Folders(_machine).Single());
        Directory.CreateDirectory(McpConfigLocation.VsCode.Folders(_machine).Single());
        _workspace.Also["PATH"] = string.Join(Path.PathSeparator, FakeCommands(), Path.GetDirectoryName(Built.Keypaste), System.Environment.GetEnvironmentVariable("PATH"));
    }

    // The same app host starts claude.dll under either command name, without changing the build other tests use.
    private string FakeCommands()
    {
        var bin = Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName;
        var command = Built.FakeClaude;
        File.Copy(command, Path.Combine(bin, $"devin{Path.GetExtension(command)}"));
        File.Copy(command, Path.Combine(bin, Path.GetFileName(command)));

        foreach (var extension in new[] { "dll", "runtimeconfig.json", "deps.json" })
        {
            var file = Path.ChangeExtension(command, extension);
            File.Copy(file, Path.Combine(bin, Path.GetFileName(file)));
        }

        return bin;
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
        var configuration = McpClientCatalog.Find(tool)?.Configuration ?? throw new InvalidOperationException($"no settings for {tool}");
        var settings = configuration.PathOn(_machine);
        Assert.True(File.Exists(settings), $"connecting wrote nothing in {tool}'s settings");
        var server = JsonElement.Parse(File.ReadAllText(settings)).GetProperty(configuration.ServersKey).GetProperty("keypaste");
        return (server.GetProperty("command").GetString()!, [.. server.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!)]);
    }

    public void Dispose() => _workspace.Dispose();
}
