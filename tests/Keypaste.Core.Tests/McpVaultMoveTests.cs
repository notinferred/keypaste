using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Clients;
using Keypaste.Core.Processes;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Moving a vault's file points the AI tools whose registrations named its old place at the new one, through setup's own plan,
/// and leaves alone every tool whose entry keypaste did not write as it stands.
/// </summary>
/// <remarks>Every tool's file is under a temporary home and every command goes to a recording runner, so no test reaches a real tool.</remarks>
[Trait("Level", "Integration")]
public sealed class McpVaultMoveTests : IDisposable
{
    private const UnixFileMode _executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-vault-move-").FullName;

    private static McpClient Cursor => McpClientCatalog.Find("cursor")!;

    private static McpClient Claude => McpClientCatalog.Find("claude-code")!;

    private static McpClient Vscode => McpClientCatalog.Find("vscode")!;

    private string Home => Path.Combine(_directory, "home");

    private string Bin => Path.Combine(_directory, "bin");

    private string Old => Path.Combine(_directory, "old", "vault.kdbx");

    private string New => Path.Combine(_directory, "new", "vault.kdbx");

    private string Other => Path.Combine(_directory, "other.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Moving a vault broke the AI tools pinned to it by path (BACKLOG, founder, 2026-11-30).</summary>
    [Fact]
    public void Tools_pinned_to_the_old_file_are_pointed_at_the_new_one_with_setups_plan()
    {
        var cursor = SeedEntry(Cursor, Registration(Cursor, [Old, Other]));
        var original = File.ReadAllText(cursor);
        var claude = Plant("claude");
        SeedEntry(Claude, Registration(Claude, [Old]));
        var runner = new RecordingRunner();

        var repointed = McpVaultMove.Repoint(Machine(), runner, home: null, approverOverride: null, Old, New);

        Assert.Equal(["claude-code", "cursor"], repointed.Select(tool => tool.Client.Id));
        Assert.All(repointed, tool => Assert.True(tool.Repointed, $"{tool.Client.Id}: {tool.Problem}"));
        Assert.Equal(Registration(Cursor, [New, Other]).CommandLine(), Launch(cursor));
        Assert.Equal(original, File.ReadAllText(McpConfigFile.BackupPath(cursor)));
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal(["mcp", "remove", "--scope", "user", "keypaste"], runner.Calls[0].Arguments);
        Assert.Equal(Claude.AddArguments(Registration(Claude, [New])), runner.Calls[1].Arguments);
        Assert.All(runner.Calls, call => Assert.Equal(claude, call.FileName));
    }

    [Fact]
    public void Tools_not_pinned_to_the_old_file_are_neither_listed_nor_written()
    {
        var cursor = SeedEntry(Cursor, Registration(Cursor, [Other]));
        var vscode = Seed(Vscode, """{"servers": {"other": {"command": "other"}}}""");
        var before = (File.ReadAllText(cursor), File.ReadAllText(vscode));

        Assert.Empty(McpVaultMove.Repoint(Machine(), new RecordingRunner(), home: null, approverOverride: null, Old, New));

        Assert.Equal(before, (File.ReadAllText(cursor), File.ReadAllText(vscode)));
        Assert.False(File.Exists(McpConfigFile.BackupPath(cursor)));
    }

    [Fact]
    public void An_entry_keypaste_did_not_write_as_it_stands_is_named_and_left_alone()
    {
        var entry = Registration(Cursor, [Old]).FileEntry(typed: false);
        ((JsonArray)entry["args"]!).Add("--verbose");
        var cursor = Seed(Cursor, new JsonObject { ["mcpServers"] = new JsonObject { [McpClientCatalog.ServerName] = entry } }.ToJsonString());
        var before = File.ReadAllText(cursor);

        var tool = Assert.Single(McpVaultMove.Repoint(Machine(), new RecordingRunner(), home: null, approverOverride: null, Old, New));

        Assert.Equal("cursor", tool.Client.Id);
        Assert.False(tool.Repointed);
        Assert.Contains("holds more than keypaste setup writes", tool.Problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(cursor));
        Assert.Equal($"keypaste setup --tool cursor --vault \"{New}\"", McpVaultMove.SetupCommand(tool.Client, New));
    }

    /// <summary>Under another home the pipe a tool reaches the vault's owner on is named from the vault's place, so it moves with it.</summary>
    [Fact]
    public void Under_another_home_the_owners_pipe_moves_with_the_vault()
    {
        var home = Path.Combine(_directory, "keypaste-home");
        var cursor = SeedEntry(Cursor, Registration(Cursor, [Old], home));

        var tool = Assert.Single(McpVaultMove.Repoint(Machine(), new RecordingRunner(), home, approverOverride: null, Old, New));

        Assert.True(tool.Repointed, tool.Problem);
        var moved = Registration(Cursor, [New], home);
        Assert.NotEqual(Registration(Cursor, [Old], home).ApproverName, moved.ApproverName);
        Assert.Equal(moved.CommandLine(), Launch(cursor));
    }

    /// <summary>A rewrite replaces the whole entry, so an entry holding anything setup does not write, which the rewrite would drop, is left alone.</summary>
    [Theory]
    [InlineData("env", """{"KEYPASTE_HOME": "/elsewhere"}""")]
    [InlineData("cwd", "\"/work\"")]
    [InlineData("disabled", "true")]
    public void A_file_tools_entry_with_a_member_setup_does_not_write_is_named_and_left_alone(string member, string value)
    {
        var entry = Registration(Cursor, [Old]).FileEntry(typed: false);
        entry[member] = JsonNode.Parse(value);
        var cursor = Seed(Cursor, new JsonObject { ["mcpServers"] = new JsonObject { [McpClientCatalog.ServerName] = entry } }.ToJsonString());
        var before = File.ReadAllText(cursor);

        var tool = Assert.Single(McpVaultMove.Repoint(Machine(), new RecordingRunner(), home: null, approverOverride: null, Old, New));

        Assert.False(tool.Repointed);
        Assert.Contains("holds more than keypaste setup writes", tool.Problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(cursor));
    }

    /// <summary>A tool's own add may say the entry is stdio and sets no variables; anything more, such as a timeout or a variable, keeps the tool from being rewritten.</summary>
    [Theory]
    [InlineData("""{"type": "stdio", "env": {}}""", true)]
    [InlineData("""{"timeout": 5}""", false)]
    [InlineData("""{"env": {"KEYPASTE_HOME": "/elsewhere"}}""", false)]
    [InlineData("""{"includeTools": ["find_access"]}""", false)]
    public void A_command_tools_entry_is_rewritten_only_when_it_holds_no_more_than_its_own_add_writes(string extra, bool rewritten)
    {
        Plant("claude");
        var entry = Registration(Claude, [Old]).FileEntry(typed: false);

        foreach (var (name, value) in JsonNode.Parse(extra)!.AsObject())
        {
            entry[name] = value?.DeepClone();
        }

        Seed(Claude, new JsonObject { ["mcpServers"] = new JsonObject { [McpClientCatalog.ServerName] = entry } }.ToJsonString());
        var runner = new RecordingRunner();

        var tool = Assert.Single(McpVaultMove.Repoint(Machine(), runner, home: null, approverOverride: null, Old, New));

        Assert.Equal(rewritten, tool.Repointed);
        Assert.Equal(rewritten ? 2 : 0, runner.Calls.Count);
    }

    [Fact]
    public void A_codex_table_with_a_key_setup_does_not_write_is_named_and_left_alone()
    {
        var codex = McpClientCatalog.Find("codex")!;
        Plant("codex");
        var line = Registration(codex, [Old]).CommandLine();
        var arguments = string.Join(", ", line.Skip(1).Select(argument => $"'{argument}'"));
        var path = Seed(codex, $"[mcp_servers.keypaste]\ncommand = '{line[0]}'\nargs = [{arguments}]\nenabled = false\n");
        var runner = new RecordingRunner();

        var tool = Assert.Single(McpVaultMove.Repoint(Machine(), runner, home: null, approverOverride: null, Old, New));

        Assert.False(tool.Repointed);
        Assert.Empty(runner.Calls);
        Assert.EndsWith("enabled = false\n", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void A_custom_label_and_a_narrower_exposure_are_kept_through_the_move()
    {
        var cursor = SeedEntry(Cursor, Registration(Cursor, [Old], label: "deploy-bot", expose: ["env/**"]));

        var tool = Assert.Single(McpVaultMove.Repoint(Machine(), new RecordingRunner(), home: null, approverOverride: null, Old, New));

        Assert.True(tool.Repointed, tool.Problem);
        Assert.Equal(Registration(Cursor, [New], label: "deploy-bot", expose: ["env/**"]).CommandLine(), Launch(cursor));
    }

    [Fact]
    public void A_pipe_set_with_keypaste_approver_is_kept_through_the_move_and_one_set_otherwise_is_not_rewritten()
    {
        var cursor = SeedEntry(Cursor, Registration(Cursor, [Old], approver: "my-approver"));

        var unset = Assert.Single(McpVaultMove.Repoint(Machine(), new RecordingRunner(), home: null, approverOverride: null, Old, New));
        Assert.False(unset.Repointed);

        var set = Assert.Single(McpVaultMove.Repoint(Machine(), new RecordingRunner(), home: null, approverOverride: "my-approver", Old, New));
        Assert.True(set.Repointed, set.Problem);
        Assert.Equal(Registration(Cursor, [New], approver: "my-approver").CommandLine(), Launch(cursor));
    }

    /// <summary>A tool whose add fails after its earlier entry was removed holds no keypaste entry at all, which the person is told.</summary>
    [Fact]
    public void An_add_that_fails_after_the_removal_says_the_entry_was_removed()
    {
        Plant("claude");
        SeedEntry(Claude, Registration(Claude, [Old]));

        var tool = Assert.Single(McpVaultMove.Repoint(Machine(), new RecordingRunner { RefuseAdd = "scope is read-only" }, home: null, approverOverride: null, Old, New));

        Assert.False(tool.Repointed);
        Assert.True(tool.Removed);
        Assert.Equal("scope is read-only", tool.Problem);
    }

    /// <summary>An edit is checked against the entry as it was read, so a tool that changed its entry since is left alone.</summary>
    [Fact]
    public void An_edit_of_an_entry_changed_since_it_was_read_writes_nothing()
    {
        var path = SeedEntry(Cursor, Registration(Cursor, [Other]));
        var before = File.ReadAllText(path);
        var edit = new McpConfigEdit(path, "mcpServers", Registration(Cursor, [New]).FileEntry(typed: false))
        {
            Replaces = Registration(Cursor, [Old]).FileEntry(typed: false),
        };

        var outcome = McpConfigFile.Apply(edit);

        Assert.Equal(McpConfigOutcomeKind.Refused, outcome.Kind);
        Assert.Contains("changed since keypaste read it", outcome.Problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(path));
    }

    private McpServerRegistration Registration(
        McpClient client,
        IReadOnlyList<string> vaults,
        string? home = null,
        string? label = null,
        IReadOnlyList<string>? expose = null,
        string? approver = null)
    {
        Assert.True(McpServerLocator.TryPin(Machine(), home, approver, vaults, chosenVault: null, out var pins));
        Assert.True(McpServerRegistration.TryCreate(
            new McpServerCommand(Path.Combine(_directory, "keypaste"), [McpServerLocator.BridgeArgument]),
            pins,
            label ?? client.Id,
            expose ?? [],
            out var registration,
            out var error), error);

        return registration;
    }

    private string SeedEntry(McpClient client, McpServerRegistration registration) =>
        Seed(client, new JsonObject
        {
            [client.Configuration!.ServersKey] = new JsonObject { [McpClientCatalog.ServerName] = registration.FileEntry(client.TypedEntry) },
        }.ToJsonString());

    private string Seed(McpClient client, string text)
    {
        var path = client.Configuration!.PathOn(Machine())!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static List<string> Launch(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var entry = json.RootElement.GetProperty("mcpServers").GetProperty(McpClientCatalog.ServerName);

        return [entry.GetProperty("command").GetString()!, .. entry.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!)];
    }

    private string Plant(string command)
    {
        Directory.CreateDirectory(Bin);
        var path = Path.Combine(Bin, OperatingSystem.IsWindows() ? command + ".exe" : command);
        File.WriteAllText(path, "#!/bin/sh\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, _executable);
        }

        return path;
    }

    private McpClientMachine Machine()
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOME"] = Home,
            ["USERPROFILE"] = Home,
            ["APPDATA"] = Path.Combine(Home, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(Home, "AppData", "Local"),
            ["PATH"] = Bin,
        };

        return McpClientMachine.From(name => variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform);
    }

    private sealed class RecordingRunner : IProcessRunner
    {
        internal List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = [];

        internal string? RefuseAdd { get; init; }

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            if (arguments is ["--version"])
            {
                return new ProcessResult(ToolFound: true, ExitCode: 0, "1.0.0", string.Empty);
            }

            Calls.Add((fileName, [.. arguments]));

            return RefuseAdd is { } refusal && arguments is [_, "add", ..]
                ? new ProcessResult(ToolFound: true, ExitCode: 1, string.Empty, refusal)
                : new ProcessResult(ToolFound: true, ExitCode: 0, string.Empty, string.Empty);
        }
    }
}
