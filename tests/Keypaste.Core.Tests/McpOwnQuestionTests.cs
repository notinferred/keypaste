using System.Text;
using Keypaste.Core.Clients;
using Xunit;

namespace Keypaste.Core.Tests;

[Trait("Level", "Integration")]
public sealed class McpOwnQuestionTests : IDisposable
{
    private const string _codexEntry = "[mcp_servers.keypaste]\ncommand = \"/k/keypaste\"\nargs = [\"mcp\"]\n";

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-own-question").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Theory]
    [InlineData("claude-code", ".claude/settings.json")]
    [InlineData("codex", ".codex/config.toml")]
    [InlineData("gemini-cli", ".gemini/policies/keypaste.toml")]
    [InlineData("devin", ".config/devin/config.json")]
    public void Stopping_the_question_is_seen_afterwards_and_letting_it_back_leaves_no_trace_of_the_two_tools(string id, string file)
    {
        var question = Question(id)!;
        Assert.Equal(InHome(file), question.Path);
        Assert.False(question.IsStopped);

        Assert.Equal(McpConfigOutcomeKind.Written, question.Edit(stops: true).Apply().Kind);
        Assert.True(Question(id)!.IsStopped);
        Assert.Equal(McpConfigOutcomeKind.Unchanged, question.Edit(stops: true).Apply().Kind);

        Assert.Equal(McpConfigOutcomeKind.Written, question.Edit(stops: false).Apply().Kind);
        Assert.False(Question(id)!.IsStopped);
        Assert.False(File.Exists(question.Path) && File.ReadAllText(question.Path).Contains("ask", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("vscode")]
    [InlineData("cursor")]
    [InlineData("claude-desktop")]
    public void A_tool_that_cannot_be_limited_to_finding_and_asking_is_not_offered_it(string id) => Assert.Null(Question(id));

    [Fact]
    public void A_moved_settings_folder_is_not_guessed_at() =>
        Assert.Null(McpOwnQuestion.Read(McpClientCatalog.Find("claude-code")!, Machine(("CLAUDE_CONFIG_DIR", "/elsewhere"))));

    [Theory]
    [InlineData("{\n  // mine\n  \"model\": \"opus\",\n  \"permissions\": {\n    \"deny\": [\"Read(./.env)\"],\n    \"allow\": [\n      \"Bash(ls)\", // listing\n      \"WebSearch\"\n    ]\n  }\n}\n")]
    [InlineData("{ \"permissions\": { \"allow\": [\"Bash(ls)\"] }, \"theme\": \"dark\" }")]
    [InlineData("{\n  \"permissions\": {\n    \"allow\": [ ]\n  }\n}\n")]
    public void Everything_else_in_the_settings_comes_back_byte_for_byte(string settings)
    {
        var file = Written(".claude/settings.json", settings);

        Assert.Equal(McpConfigOutcomeKind.Written, Question("claude-code")!.Edit(stops: true).Apply().Kind);
        var stopped = File.ReadAllText(file);
        Assert.Contains("\"mcp__keypaste__find\"", stopped, StringComparison.Ordinal);
        Assert.Contains("\"mcp__keypaste__ask\"", stopped, StringComparison.Ordinal);

        foreach (var other in new[] { "run", "save", "change" })
        {
            Assert.DoesNotContain("mcp__keypaste__" + other, stopped, StringComparison.Ordinal);
        }

        Assert.Equal(McpConfigOutcomeKind.Written, Question("claude-code")!.Edit(stops: false).Apply().Kind);
        Assert.Equal(settings, File.ReadAllText(file));
    }

    [Theory]
    [InlineData("{ \"permissions\": [] }")]
    [InlineData("{ \"permissions\": { \"allow\": \"all\" } }")]
    [InlineData("not settings")]
    public void Settings_keypaste_does_not_understand_are_left_alone(string settings)
    {
        var file = Written(".claude/settings.json", settings);

        var outcome = Question("claude-code")!.Edit(stops: true).Apply();

        Assert.Equal(McpConfigOutcomeKind.Refused, outcome.Kind);
        Assert.Contains(file, outcome.Problem, StringComparison.Ordinal);
        Assert.Equal(settings, File.ReadAllText(file));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Codex_tables_go_after_what_is_there_and_come_out_whole(string ending)
    {
        var before = ("model = \"gpt\"\n\n" + _codexEntry + "\n[mcp_servers.other]\ncommand = \"o\"\n").ReplaceLineEndings(ending);
        var file = Written(".codex/config.toml", before);

        Assert.Equal(McpConfigOutcomeKind.Written, Question("codex")!.Edit(stops: true).Apply().Kind);
        Assert.Equal(
            before + ("\n[mcp_servers.keypaste.tools.find]\napproval_mode = \"approve\"\n\n[mcp_servers.keypaste.tools.ask]\napproval_mode = \"approve\"\n").ReplaceLineEndings(ending),
            File.ReadAllText(file));

        Assert.Equal(McpConfigOutcomeKind.Written, Question("codex")!.Edit(stops: false).Apply().Kind);
        Assert.Equal(before, File.ReadAllText(file));
    }

    [Theory]
    [InlineData("[mcp_servers.keypaste.tools.find]\napproval_mode = \"prompt\"\n")]
    [InlineData("[mcp_servers.\"keypaste\".tools.ask]\napproval_mode = \"prompt\"\n")]
    [InlineData("[mcp_servers.keypaste]\ncommand = \"k\"\ntools = { find = { approval_mode = \"prompt\" } }\n")]
    public void What_the_person_set_in_Codex_themselves_is_never_changed(string config)
    {
        var file = Written(".codex/config.toml", config);

        Assert.Equal(McpConfigOutcomeKind.Refused, Question("codex")!.Edit(stops: true).Apply().Kind);
        Assert.NotEqual(McpConfigOutcomeKind.Written, Question("codex")!.Edit(stops: false).Apply().Kind);
        Assert.Equal(config, File.ReadAllText(file));
    }

    [Fact]
    public void A_policy_file_the_person_changed_is_not_deleted()
    {
        var file = Written(".gemini/policies/keypaste.toml", "# mine\n");

        Assert.Equal(McpConfigOutcomeKind.Refused, Question("gemini-cli")!.Edit(stops: true).Apply().Kind);
        Assert.Equal(McpConfigOutcomeKind.Unchanged, Question("gemini-cli")!.Edit(stops: false).Apply().Kind);
        Assert.Equal("# mine\n", File.ReadAllText(file));
    }

    [Fact]
    public void Nothing_is_written_about_the_question_unless_the_person_chose_it_and_removing_takes_it_back()
    {
        var claude = McpClientCatalog.Find("claude-code")!;
        var program = new McpClientProgram("/h/claude", []);
        var detection = new McpClientDetection(McpClientPlatform.Linux, Found: true, program, ConfigPath: null, Problem: null) { OwnQuestion = Question("claude-code") };
        var entry = new McpEntryReading(McpEntryPresence.Present, "/h/.claude.json", Reason: null);

        Assert.DoesNotContain(McpClientSetup.Remove(claude, detection, entry).Steps, step => step is McpOwnQuestionEdit);

        detection.OwnQuestion!.Edit(stops: true).Apply();
        detection = detection with { OwnQuestion = Question("claude-code") };

        var removal = McpClientSetup.Remove(claude, detection, entry);
        Assert.Contains("remove mcp__keypaste__find and mcp__keypaste__ask from permissions.allow", removal.Display, StringComparison.Ordinal);
    }

    private string Written(string file, string text)
    {
        var path = InHome(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
        return path;
    }

    private string InHome(string file) => Path.GetFullPath(Path.Combine(_home, file));

    private McpOwnQuestion? Question(string id) => McpOwnQuestion.Read(McpClientCatalog.Find(id)!, Machine());

    private McpClientMachine Machine(params (string Name, string Value)[] set) =>
        McpClientMachine.From(
            name => name switch
            {
                "HOME" or "USERPROFILE" => _home,

                // Devin keeps its settings here on Windows, and in ~/.config elsewhere.
                "APPDATA" => Path.Combine(_home, ".config"),
                _ => Array.Find(set, pair => pair.Name == name).Value,
            },
            McpClientMachine.CurrentPlatform);
}
