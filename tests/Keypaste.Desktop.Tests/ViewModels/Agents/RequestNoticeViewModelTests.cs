using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>The request a page of settings was opened from, as the page says it.</summary>
[Trait("Level", "Integration")]
public sealed class RequestNoticeViewModelTests
{
    [Fact]
    public void It_says_who_waits_for_what_and_how_much_longer()
    {
        using var on = new AgentsSample().WithClaude();
        using var notice = Notice(on, Command(on, on.Database));
        Assert.Equal("Claude Code wants to use your keypaste-services dev keys", notice.Title);
        Assert.Equal("To run npm run migrate · Waits 58 minutes more", Word.Join(notice.About));
        Assert.Equal("npm run migrate", Assert.Single(notice.About, word => word.IsName).Text);
        Assert.True(notice.IsWaiting);
    }

    [Theory]
    [InlineData(1, "To run npm run migrate · Waits 58 minutes more")]
    [InlineData(2, "Both marked rows decide · Waits 58 minutes more")]
    [InlineData(3, "All marked rows decide · Waits 58 minutes more")]
    public void A_request_for_two_projects_keys_names_both_and_says_which_rows_decide(int rows, string about)
    {
        using var on = new AgentsSample().WithClaude();
        using var notice = Notice(on, Command(on, In(AgentsSample.Services, "API_KEY"), In("shopfront", "PORT")));
        notice.MarkedRows = rows;
        Assert.Equal("Claude Code wants keys from keypaste-services and shopfront", notice.Title);
        Assert.Equal(about, Word.Join(notice.About));

        AskedKey In(string project, string name) => on.Access.Key(project, "dev", name) with { In = on.Access.Place(project, "dev") };
    }

    [Theory]
    [InlineData(AskedFor.Read, "Claude Code wants to read a value")]
    [InlineData(AskedFor.Trash, "Claude Code wants to move this item to Trash")]
    [InlineData(AskedFor.DeleteForever, "Claude Code wants to delete this item forever")]
    [InlineData(AskedFor.Add, "Claude Code wants to add DATABASE_URL")]
    [InlineData(AskedFor.Save, "Claude Code wants to replace DATABASE_URL")]
    [InlineData(AskedFor.Pick, "Claude Code wants to use a key")]
    [InlineData(AskedFor.PickToRead, "Claude Code wants to read a value")]
    public void Every_kind_of_request_has_its_words(AskedFor what, string title)
    {
        using var on = new AgentsSample().WithClaude();
        using var notice = Notice(on, Command(on, on.Database) with { For = what, What = string.Empty });
        Assert.Equal(title, notice.Title);
        Assert.EndsWith("Waits 58 minutes more", Word.Join(notice.About), StringComparison.Ordinal);
    }

    /// <summary>A key it can't see is named by what the tool wants with it, since the card's own title is for the person alone.</summary>
    [Theory]
    [InlineData(AskedFor.Save, "Claude Code wants to save DATABASE_URL")]
    [InlineData(AskedFor.Add, "Claude Code wants to add DATABASE_URL")]
    public void A_hidden_key_has_its_words(AskedFor what, string title)
    {
        using var on = new AgentsSample().WithClaude();
        using var notice = Notice(on, Command(on, on.Database) with { For = what, What = string.Empty, HiddenKeyExists = true });
        Assert.Equal(title, notice.Title);
        Assert.StartsWith(title, notice.Said, StringComparison.Ordinal);
    }

    /// <summary>What a tool nobody can check is allowed ends as it quits, and the notice says so as the menu does.</summary>
    [Theory]
    [InlineData(RequestEnd.WentThrough, "Later ones go through too, until my-helper quits")]
    [InlineData(RequestEnd.GoesThroughWhenAskedAgain, "It stopped waiting. Later ones go through too, until my-helper quits")]
    internal void An_allow_that_ends_with_the_tools_run_says_so(RequestEnd end, string about)
    {
        using var on = new AgentsSample().WithHelper();
        using AgentsViewModel screen = new(on, on, null, on.Clock, () => { });
        AgentQuestion question = new(Command(on, on.Database) with { Who = Who.Agent("my-helper"), Agent = "my-helper", Tool = null }) { IsRecognized = true };
        using RequestNoticeViewModel notice = new(question, AgentsSample.Now.AddMinutes(58), on.Clock, () => { }, run => run());
        screen.OpenSettings(question, notice);
        notice.End(end);
        Assert.Equal(about, Word.Join(notice.About));
        Assert.EndsWith(about, notice.Said, StringComparison.Ordinal);
    }

    /// <summary>A question about switches says what they would let the tool do, and any one of them can be what it needs, so none is said to decide with the others.</summary>
    [Theory]
    [InlineData("Claude Code wants to read values", "Read values is off for Claude Code · Waits 58 minutes more", ScopeKind.ReadValues)]
    [InlineData("Claude Code wants to use logins and notes", "Logins and notes are off for Claude Code · Waits 58 minutes more", ScopeKind.Logins, ScopeKind.Notes)]
    public void Switches_that_are_off_have_their_words(string title, string about, params ScopeKind[] off)
    {
        using var on = new AgentsSample().WithClaude();
        using var notice = Notice(on, Command(on) with { For = AskedFor.SwitchOn, What = string.Empty, SwitchesOff = off });
        notice.MarkedRows = off.Length;
        Assert.Equal((title, about), (notice.Title, Word.Join(notice.About)));
    }

    /// <summary>The minutes pass on the page while a screen reader is told nothing new.</summary>
    [Fact]
    public void The_minutes_pass_quietly_down_to_the_last_one()
    {
        using var on = new AgentsSample().WithClaude();
        using var notice = Notice(on, Command(on, on.Database), TimeSpan.FromSeconds(150));
        notice.Follow();
        var said = notice.Said;
        List<string> seen = [Word.Join(notice.About)];
        notice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(notice.About))
            {
                seen.Add(Word.Join(notice.About));
            }
        };

        for (var second = 0; second < 200; second++)
        {
            on.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(["Waits 3 minutes more", "Waits 2 minutes more", "Waits 1 minute more"], seen.Select(about => about[(about.LastIndexOf('·') + 2)..]));
        Assert.Equal(said, notice.Said);
        Assert.True(notice.IsWaiting);
    }

    [Theory]
    [InlineData(RequestEnd.WentThrough, "check", "This request went through", "Later ones go through too, until you change it")]
    [InlineData(RequestEnd.GoesThroughWhenAskedAgain, "clock", "Goes through when Claude Code asks again", "It stopped waiting. Later ones go through too, until you change it")]
    [InlineData(RequestEnd.Refused, "x", "This request was refused", "Nothing was given. Later ones are refused too")]
    [InlineData(RequestEnd.RanOut, "clock", "This request ran out", "Nothing was given. What you pick here is for later ones")]
    internal void Each_end_says_what_it_means_and_the_first_one_stays(RequestEnd end, string icon, string title, string about)
    {
        using var on = new AgentsSample().WithClaude();
        using var notice = Notice(on, Command(on, on.Database));
        notice.MarkedRows = 2;
        notice.Follow();
        notice.End(end);
        notice.End(end == RequestEnd.Refused ? RequestEnd.WentThrough : RequestEnd.Refused);
        on.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal((icon, title, about), (notice.Icon, notice.Title, Word.Join(notice.About)));
        Assert.Equal($"{title}. {about}", notice.Said);
        Assert.True(notice.HasEnded);
    }

    [Fact]
    public void The_page_drops_it_with_its_marks()
    {
        using var on = new AgentsSample().WithThree();
        using AgentsViewModel screen = new(on, on, null, on.Clock, () => { });
        var place = on.Access.Place(AgentsSample.Services, "dev");
        DecidingSettings settings = new(AgentsSample.Claude) { Access = [new AccessSetting(AccessActions.Use, new AccessPlace { Vault = on.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId })] };
        using var notice = Notice(on, Command(on, on.Database));
        screen.OpenSettings(settings, notice);
        Assert.Same(notice, screen.Page!.Request);
        Assert.Equal(1, notice.MarkedRows);
        screen.Page.DismissRequestCommand.Execute(null);
        Assert.False(screen.Page.HasRequest);
        Assert.DoesNotContain(screen.Page.Access.Projects, row => row.IsMarked);

        screen.OpenSettings(settings, notice);
        screen.OpenSettings(settings);
        Assert.False(screen.Page.HasRequest);
    }

    private static AgentAsk Command(AgentsSample on, params AskedKey[] keys) =>
        new(Who.Agent(AgentsSample.Claude), "Claude Code", AskedFor.Command, keys) { Tool = AgentsSample.Claude, What = "npm run migrate", In = keys.Length == 1 ? on.Access.Place(AgentsSample.Services, "dev") : null, At = AgentsSample.Now };

    private static RequestNoticeViewModel Notice(AgentsSample on, AgentAsk ask, TimeSpan? left = null) =>
        new(new AgentQuestion(ask), AgentsSample.Now + (left ?? TimeSpan.FromMinutes(58)), on.Clock, () => on.Asked.Add("back"), run => run());
}
