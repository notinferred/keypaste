using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>Which settings a request opens, and what each answer there comes to for it.</summary>
[Trait("Level", "Integration")]
public sealed class DecidingSettingsTests
{
    private static readonly string[] _prints = ["sh", "-c", "cat .env"];

    [Fact]
    public void A_hidden_key_opens_what_hides_it()
    {
        using var on = new AgentsSample().WithClaude();
        var outside = on.Northwind();

        Assert.Equal(
            new ScopeSetting(ScopeKind.Projects, on.Access.Place(AgentsSample.Services, "dev").ProjectId),
            Assert.Single(Of(on, new(Command(on, on.Database) with { For = AskedFor.Save, HiddenKeyExists = true })).Scope));
        Assert.Equal(new ScopeSetting(ScopeKind.Logins), Assert.Single(Of(on, new(Command(on, outside) with { In = null, For = AskedFor.Save, HiddenKeyExists = true })).Scope));
    }

    [Fact]
    public void A_switch_that_is_off_opens_Scope_at_each_one()
    {
        using var on = new AgentsSample().WithClaude();
        var reading = Of(on, new(Command(on, on.Database) with { For = AskedFor.Read }) { IsReadingOff = true });
        Assert.Equal((AgentTab.Scope, new ScopeSetting(ScopeKind.ReadValues)), (reading.Tab, Assert.Single(reading.Scope)));

        var kinds = Of(on, new(new AgentAsk(Who.Agent(AgentsSample.Claude), "Claude Code", AskedFor.SwitchOn, []) { SwitchesOff = [ScopeKind.Logins, ScopeKind.Notes] }));
        Assert.Equal([new ScopeSetting(ScopeKind.Logins), new ScopeSetting(ScopeKind.Notes)], kinds.Scope);
        Assert.Empty(kinds.Access);
    }

    /// <summary>A command that shows what it is given needs both answers, and only the one that still asks is opened.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_command_that_shows_a_key_opens_using_and_reading_it(bool isUseAllowed)
    {
        using var on = new AgentsSample().WithClaude().Scope(Who.AllAgents, page => page.Turn(ScopeKind.ReadValues, isOn: true));

        if (isUseAllowed)
        {
            on.Keep(Who.Agent(AgentsSample.Claude), "dev", AccessRule.Allow);
        }

        var ask = Command(on, on.Database) with { Exposure = CommandExposure.Judge(_prints, ["DATABASE_URL"]) };
        var settings = Of(on, new(ask));

        Assert.Equal(AgentTab.Access, settings.Tab);
        Assert.Equal(isUseAllowed ? [AccessActions.Read] : [AccessActions.Commands, AccessActions.Read], settings.Access.Select(setting => setting.Actions));
        Assert.Equal(AccessRule.Ask, DecidingSettings.AnswerTo(ask, on.Current, AgentsSample.Now));
    }

    [Fact]
    public void Keys_of_two_projects_mark_the_row_of_each()
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var screen = Screen(on);
        var question = Asks(TwoProjects(on));

        using var notice = Open(screen, on, question);

        Assert.Equal(2, screen.Page!.Access.Reached.Count);
        Assert.Equal(["keypaste-services dev", "shopfront dev"], screen.Page.Access.Projects.Where(row => row.IsMarked).Select(row => row.FullName));
        Assert.Equal(2, notice.MarkedRows);
    }

    [Theory]
    [InlineData("a command", true)]
    [InlineData("a value the person types", false)]
    [InlineData("keys of two projects", false)]
    public void Each_answer_says_what_it_comes_to_for_the_request(string what, bool goesThrough)
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var screen = Screen(on);
        using var notice = Open(screen, on, Asks(what.StartsWith("keys", StringComparison.Ordinal) ? TwoProjects(on) : Command(on, on.Database)) with { CanGoThrough = !what.Contains("types", StringComparison.Ordinal) });
        var row = screen.Page!.Access.Projects.First(each => each.IsMarked);

        Assert.Equal(
            [
                (AccessRule.Ask, Strings.ThisRequestKeepsWaitingLaterOnesAsk),
                (AccessRule.Allow, goesThrough ? Strings.ThisRequestGoesThroughLaterOnesToo : Strings.ThisRequestKeepsWaitingOnesLikeItStillAsk),
                (AccessRule.Block, Strings.ThisRequestIsRefusedLaterOnesToo),
            ],
            Answers(row));
        Assert.Contains(row.Choices, choice => choice.Label == Strings.StaysUntilYouChangeIt);

        // Only the marked rows tell of the request, and none does once it ended.
        Assert.DoesNotContain(Answers(screen.Page.Access.Everything[0]), answer => answer.Under.StartsWith("This request", StringComparison.Ordinal));
        notice.End(RequestEnd.RanOut);
        Assert.DoesNotContain(Answers(row), answer => answer.Under.StartsWith("This request", StringComparison.Ordinal));
    }

    /// <summary>Allowing the second of two rows lets the request through, since the first is allowed by then.</summary>
    [Fact]
    public void The_last_of_two_rows_lets_it_through()
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var screen = Screen(on);
        on.Keep(Who.Agent(AgentsSample.Claude), "dev", AccessRule.Allow);
        using var notice = Open(screen, on, Asks(TwoProjects(on)));

        var row = Assert.Single(screen.Page!.Access.Projects, each => each.IsMarked);

        Assert.Equal("shopfront dev", row.FullName);
        Assert.Contains((AccessRule.Allow, Strings.ThisRequestGoesThroughLaterOnesToo), Answers(row));
    }

    /// <summary>What hides a key from a tool that has no page is what all agents can find, also where All agents isn't listed.</summary>
    [Theory]
    [InlineData("", 3)]
    [InlineData("gemini-cli", 3)]
    [InlineData("gemini-cli", 1)]
    [InlineData("gemini-cli", 0)]
    public void A_hidden_key_opens_all_agents_for_a_tool_with_no_page(string name, int connected)
    {
        using var on = new AgentsSample();
        _ = connected switch { 3 => on.WithThree(), 1 => on.WithClaude(), _ => on };
        using var screen = Screen(on);
        var ask = Command(on, on.Database) with { For = AskedFor.Save, HiddenKeyExists = true, Who = name.Length > 0 ? Who.Agent(name) : Who.Unnamed, Agent = name, Tool = null };

        using var notice = Open(screen, on, new AgentQuestion(ask));

        Assert.Null(screen.Connect);
        Assert.True(screen.ShowsAll);
        Assert.Equal(AgentTab.Scope, screen.Tabs.Chosen);
        Assert.Same(notice, screen.Page!.Request);
        Assert.Equal(1, notice.MarkedRows);

        on.Scope(Who.AllAgents, page => page.Turn(ScopeKind.Logins, isOn: true));
        Assert.Same(notice, screen.Page!.Request);
        screen.Page.DismissRequestCommand.Execute(null);
        on.Scope(Who.AllAgents, page => page.Turn(ScopeKind.Logins, isOn: false));
        Assert.Equal((connected > 0, connected > 1), (screen.HasPage, screen.ShowsAll));
    }

    [Theory]
    [InlineData("gemini-cli", "Connect Gemini CLI", false, "")]
    [InlineData("my-helper", "Connect another tool", true, "my-helper")]
    [InlineData("", "", false, "")]
    public void Connect_opens_at_the_tool_that_asks(string name, string title, bool namesIt, string given)
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);

        screen.ConnectToolOf(Command(on, on.Database) with { Who = name.Length > 0 ? Who.Agent(name) : Who.AllAgents, Agent = name, Tool = null });

        var sheet = screen.Connect!;
        Assert.Equal((name.Length == 0, namesIt, given), (sheet.ChoosesTool, sheet.NamesIt, namesIt ? sheet.Name : string.Empty));

        if (title.Length > 0 && !namesIt)
        {
            Assert.Equal(title, sheet.Title);
        }

        Assert.Empty(on.Connected);
    }

    /// <summary>Another program under a connected tool's name needs the connection repaired, and one the person said isn't theirs is connected again.</summary>
    [Theory]
    [InlineData(AgentConfirmation.Yes, "Repair my-helper")]
    [InlineData(AgentConfirmation.No, "Connect my-helper again")]
    public void Connect_for_a_connected_name_sets_it_up_anew(AgentConfirmation confirmed, string title)
    {
        using var on = new AgentsSample().WithHelper(AllowHolds.NotConnected, confirmed);
        using var screen = Screen(on);

        screen.ConnectToolOf(Command(on, on.Database) with { Who = Who.Agent("my-helper"), Agent = "my-helper", Tool = null, Maker = new AgentMaker(MakerCheck.Differs, "Anthropic") });

        Assert.Equal(title, screen.Connect!.Title);
    }

    private static List<(AccessRule Answer, string Under)> Answers(AgentSettingRow row) =>
        [.. new[] { AccessRule.Ask, AccessRule.Allow, AccessRule.Block }.Select(answer => (answer, row.Choices.Single(choice => choice.Label == SettingWords.Answer(answer)).Under))];

    private static DecidingSettings Of(AgentsSample on, AgentQuestion question) => DecidingSettings.Of(AgentsSample.Claude, question, on.Current, on.Contents, AgentsSample.Now);

    private static AgentsViewModel Screen(AgentsSample on) => new(on, on, null, on.Clock, () => { });

    private static RequestNoticeViewModel Open(AgentsViewModel screen, AgentsSample on, AgentQuestion question)
    {
        RequestNoticeViewModel notice = new(question, AgentsSample.Now.AddMinutes(58), on.Clock, () => { }, run => run());
        screen.OpenSettings(question, notice);
        return notice;
    }

    private static AgentQuestion Asks(AgentAsk ask) => new(ask) { IsRecognized = true };

    private static AgentAsk TwoProjects(AgentsSample on) =>
        Command(on, on.Database with { In = on.Access.Place(AgentsSample.Services, "dev") }, on.Access.Key("shopfront", "dev", "MAIL_TOKEN") with { In = on.Access.Place("shopfront", "dev") }) with { In = null };

    private static AgentAsk Command(AgentsSample on, params AskedKey[] keys) =>
        new(Who.Agent(AgentsSample.Claude), "Claude Code", AskedFor.Command, keys) { Tool = AgentsSample.Claude, What = "npm run migrate", In = on.Access.Place(AgentsSample.Services, "dev"), At = AgentsSample.Now };
}
