using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>Who a row in Activity says acted, and its agent mark, whatever name an agent gives itself (SECURITY law 3, T-10).</summary>
[Trait("Level", "UI")]
public sealed class LogRowActorTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-log-actor-").FullName;

    private string LogPath => Path.Combine(_directory, "audit.jsonl");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>An agent that calls itself by one of keypaste's own names keeps its agent mark, for a screen reader too, in a line written before lines said who acted.</summary>
    [Theory]
    [InlineData("keypaste-something")]
    [InlineData("keypaste")]
    [InlineData("keypaste app")]
    [InlineData("keypaste run")]
    [InlineData("keypaste run --session")]
    [InlineData("keypaste agents")]
    [InlineData("keypaste hook zsh")]
    [InlineData("keypaste share")]
    [InlineData("terminal")]
    [InlineData("You")]
    public void An_agent_with_one_of_keypastes_names_keeps_its_mark(string name)
    {
        var row = Row($$$"""{"v":2,"ts":"2026-12-01T10:00:00.000Z","seq":0,"pid":1,"client":{"name":"{{{name}}}"},"tool":"request_credential","args":{"entry":"work/github","field":"username"},"decision":"granted","method":"prompt","reason":"a person allowed it"}""");

        Assert.Equal((true, false, name), (row.ByAgent, row.UnderYou, row.Actor));
        Assert.Contains($", {name}, an agent, ", row.RowName, StringComparison.Ordinal);
        Assert.Equal("Allowed once", row.Result);
    }

    /// <summary>A rule changed in the app is the person's act and names the agent as what was changed, in the row and to a screen reader.</summary>
    [Fact]
    public Task A_rule_changed_in_the_app_reads_as_yours_and_names_the_agent_it_changed() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        var scope = new TypeRule(null, "claude-code", ThisVault: false, "keypaste-services", AccessRule.Block);

        Assert.True(agents.Authority.ChangeRules("claude-code", rules => rules.Setting(scope, AccessRule.Block, confirmed: false)).Changed);

        Assert.True(AuditReader.TryRead(Path.Combine(agents.Fixture.Home, "audit.jsonl"), out var entries, out _, out var error), error);
        var row = LogRow.From(Assert.Single(entries, entry => entry.Tool == "access_change"), verified: true, TimeProvider.System);
        Assert.Equal((LogRow.You, true, false), (row.Actor, row.UnderYou, row.ByAgent));
        Assert.StartsWith("Changed settings for Claude Code", row.Sentence, StringComparison.Ordinal);
        Assert.Contains($", {LogRow.You}, Changed settings for Claude Code", row.RowName, StringComparison.Ordinal);
        Assert.DoesNotContain("an agent", row.RowName, StringComparison.Ordinal);
    });

    /// <summary>A line written by an earlier keypaste for the same change, whose label is the agent, reads the same: yours, naming that agent.</summary>
    [Theory]
    [InlineData("keypaste app", LogRow.You, true)]
    [InlineData("keypaste agents", "keypaste agents", false)]
    public void An_earlier_rule_change_reads_as_who_made_it_and_names_the_agent(string client, string actor, bool byYou)
    {
        var row = Row($$$"""{"v":2,"ts":"2026-12-01T10:00:00.000Z","seq":0,"pid":1,"client":{"name":"{{{client}}}","label":"claude-code"},"tool":"access_change","args":{},"decision":"granted","method":"rules-changed","reason":"changed and sealed on this computer"}""");

        Assert.Equal((actor, byYou, false), (row.Actor, row.UnderYou, row.ByAgent));
        Assert.Equal("Changed settings for Claude Code", row.Action);
        Assert.Equal("changed and sealed on this computer", row.Detail);
        Assert.DoesNotContain("an agent", row.RowName, StringComparison.Ordinal);
    }

    /// <summary>A new line is read by the actor it records: each kind reads as itself, and only an agent carries the mark.</summary>
    [Theory]
    [InlineData("person", LogRow.You, true, false)]
    [InlineData("terminal", "keypaste-something", false, false)]
    [InlineData("hook", "keypaste-something", false, false)]
    [InlineData("browser", "Your browser", true, false)]
    [InlineData("agent", "keypaste-something", false, true)]
    [InlineData("keypaste", "keypaste-something", false, false)]
    public void Each_kind_of_party_reads_as_the_line_records_it(string kind, string actor, bool byYou, bool byAgent)
    {
        var row = Row($$$"""{"v":2,"ts":"2026-12-01T10:00:00.000Z","seq":0,"pid":1,"actor":"{{{kind}}}","client":{"name":"keypaste-something"},"tool":"run","args":{"entry":"env/acme/dev"},"decision":"granted","method":"prompt","reason":"2 variable(s)"}""");

        Assert.Equal((actor, byYou, byAgent), (row.Actor, row.UnderYou, row.ByAgent));
        Assert.Equal(byAgent, row.RowName.Contains(", an agent,", StringComparison.Ordinal));
        Assert.Equal(kind == "hook" ? "Allowed in this terminal" : "Allowed once", row.Result);
    }

    /// <summary>An agent that gave no name reads as an unknown agent, marked, which a screen reader is told once.</summary>
    [Fact]
    public void An_agent_without_a_name_is_marked_and_said_once()
    {
        var row = Row("""{"v":2,"ts":"2026-12-01T10:00:00.000Z","seq":0,"pid":1,"actor":"agent","client":{},"tool":"list_entry_names","args":{},"decision":"denied","method":"not-initialized","reason":"no client"}""");

        Assert.True(row.ByAgent);
        Assert.Contains(", unknown agent, ", row.RowName, StringComparison.Ordinal);
        Assert.DoesNotContain("an agent,", row.RowName, StringComparison.Ordinal);
    }

    private LogRow Row(string line)
    {
        File.WriteAllText(LogPath, line + "\n");
        Assert.True(AuditReader.TryRead(LogPath, out var entries, out _, out var error), error);
        return LogRow.From(Assert.Single(entries), verified: true, TimeProvider.System);
    }
}
