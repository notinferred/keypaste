using Keypaste.Core.Clients;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Agents looking for every AI tool the catalogue connects on this computer: one finding per installed tool, its own
/// configuration read only when it can be, and nothing started or written.
/// </summary>
/// <remarks>Every tool is planted under a temporary home, so no test reaches a real tool; the look is given nothing to start one with.</remarks>
[Trait("Level", "Integration")]
public sealed class McpToolSurveyTests : IDisposable
{
    private const UnixFileMode _executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-survey-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Home => Path.Combine(_directory, "home");

    private string Bin => Path.Combine(_directory, "bin");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Each_installed_tool_has_one_finding_and_one_not_installed_has_none()
    {
        Plant("claude");
        Directory.CreateDirectory(Path.Combine(Home, ".cursor"));

        var findings = await McpToolSurvey.LookAsync(Machine(), Token);

        Assert.Equal(["claude-code", "cursor"], findings.Select(finding => finding.Tool.Id));
        Assert.All(findings, finding => Assert.True(finding.Detection.Found));
    }

    [Fact]
    public async Task A_found_tool_says_whether_it_holds_keypaste_and_one_with_a_problem_is_not_read()
    {
        Plant("claude");
        Seed("claude-code", """{"mcpServers": {"keypaste": {"command": "/opt/keypaste/keypaste"}}}""");
        var cursor = Seed("cursor", """{"mcpServers": {"keypaste": {}""");
        Seed("vscode", "{}");
        Plant("codex");

        var findings = await McpToolSurvey.LookAsync(Machine(("VSCODE_PORTABLE", Path.Combine(_directory, "portable"))), Token);
        var found = findings.ToDictionary(finding => finding.Tool.Id);

        Assert.Equal(new McpToolPresence(McpToolState.Connected, Reason: null), found["claude-code"].Presence);
        Assert.Equal(new McpToolPresence(McpToolState.NotConnected, Reason: null), found["codex"].Presence);

        Assert.Equal(McpToolState.CannotTell, found["cursor"].Presence.State);
        Assert.StartsWith(cursor, found["cursor"].Presence.Reason, StringComparison.Ordinal);

        Assert.Null(found["vscode"].Reading);
        Assert.Equal(
            new McpToolPresence(McpToolState.Problem, "VSCODE_PORTABLE is set, so VS Code may keep its configuration where keypaste does not look"),
            found["vscode"].Presence);
    }

    [Fact]
    public async Task A_look_cancelled_before_it_starts_finds_nothing()
    {
        Plant("claude");
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => McpToolSurvey.LookAsync(Machine(), cancel.Token));
    }

    [Fact]
    public void A_look_cancelled_while_it_reads_reads_no_further_configuration()
    {
        Plant("claude");
        Plant("codex");
        var reads = 0;
        using var cancel = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() => McpToolSurvey.Look(
            Machine(),
            (_, _) =>
            {
                reads++;
                cancel.Cancel();
                return new McpEntryReading(McpEntryPresence.Absent, Path: null, Reason: null);
            },
            cancel.Token));

        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task Looking_writes_nothing()
    {
        Plant("claude");
        Plant("codex");
        Seed("claude-code", """{"oauthAccount": {"token": "kept"}, "mcpServers": {"keypaste": {"command": "k"}}}""");
        Seed("codex", "[mcp_servers.keypaste]\ncommand = \"k\"\n");
        Seed("cursor", """{"mcpServers": {}}""");
        var before = Snapshot();

        var findings = await McpToolSurvey.LookAsync(Machine(), Token);

        Assert.Equal(["claude-code", "codex", "cursor"], findings.Select(finding => finding.Tool.Id));
        Assert.Equal(before, Snapshot());
    }

    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private string Plant(string command)
    {
        Directory.CreateDirectory(Bin);
        var path = Path.Combine(Bin, Exe(command));
        File.WriteAllText(path, "#!/bin/sh\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, _executable);
        }

        return path;
    }

    private string Seed(string id, string text)
    {
        var path = McpClientCatalog.Find(id)!.Configuration!.PathOn(Machine())!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private List<string> Snapshot() =>
    [
        .. Directory.EnumerateFileSystemEntries(_directory, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => File.Exists(path)
                ? $"{path} {File.GetLastWriteTimeUtc(path).Ticks} {Convert.ToHexString(File.ReadAllBytes(path))}"
                : path),
    ];

    private McpClientMachine Machine(params (string Name, string Value)[] set)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOME"] = Home,
            ["USERPROFILE"] = Home,
            ["APPDATA"] = Path.Combine(Home, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(Home, "AppData", "Local"),
            ["PATH"] = Bin,
        };

        foreach (var (name, value) in set)
        {
            variables[name] = value;
        }

        return McpClientMachine.From(name => variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform);
    }
}
