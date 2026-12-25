using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An agent's page says what the engine would answer, and each change of it comes to what the person chose.</summary>
[Trait("Level", "Integration")]
public sealed class AgentAccessPageTests : IDisposable
{
    private static readonly Who _claude = Who.Agent("Claude Code");
    private static readonly Who _cursor = Who.Agent("Cursor");
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 14, 20, 0, TimeSpan.Zero);

    private readonly AccessVault _vault = new();
    private readonly AskedKey _database;
    private readonly AskedKey _production;
    private readonly AskedKey _login;

    public AgentAccessPageTests()
    {
        _database = _vault.Key("keypaste-services", "dev", "DATABASE_URL");
        _production = _vault.Key("keypaste-services", "production", "DATABASE_URL");
        _vault.Key("shopfront", "dev", "PORT");
        _login = _vault.Login("Work", "Northwind");
    }

    public void Dispose() => _vault.Dispose();

    private AgentAccessPage Page(Who? who = null, bool isAlone = true) => new(_vault, who ?? _claude, isAlone, _now, _ => "Northwind");

    private static string Line(AccessRow row) => $"{Word.Join(row.Name)}: {row.AnswerWords} {row.EndWords(_now)}".TrimEnd();

    [Fact]
    public void Nothing_is_set_before_the_person_sets_it()
    {
        Assert.Equal(["Development: Asks once", "Production: Asks once", "Everything else: Asks", "Private keys and passkeys: Asks"], Page().CanUse().Select(Line));
        Assert.Equal("Read values into the conversation: Asks", Line(Assert.Single(Page().Doing(AccessActions.Read))));
        Assert.Equal(["Make new secrets: Follows the project", "Save keys it was given: Asks", "Edit, move and Trash: Asks", "Replace secrets: Asks", "Delete forever: Asks"], AgentAccessPage.Changes.Select(action => Line(Assert.Single(Page().Doing(action)))));
        Assert.Equal(WhenItAsks.PerProject, Page().When());
        Assert.Equal("All projects", SeenChoice.Of(_vault.Current, _claude).Words());
    }

    [Fact]
    public void A_yes_from_a_card_is_a_row_of_its_own()
    {
        AgentAsk ask = new(_claude, "Claude Code", AskedFor.Command, [_database]) { In = _vault.Place("keypaste-services", "dev"), What = "npm run migrate" };
        _vault.Keep(YesTerms.Of(AgentYes.First(ask, _vault, _now)!, _vault, _now));
        Assert.Equal("keypaste-services dev: Without asking until lock", Line(Page().CanUse()[0]));
        Assert.Equal(1, Page(isAlone: false).OverrideCount);
        Assert.Empty(Page(_cursor, isAlone: false).Overrides());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_answer_of_every_row_takes_effect_whoever_it_was_set_for(bool isAlone)
    {
        var place = _vault.Place("keypaste-services", "dev");
        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) }, null, AccessRule.Allow)));
        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), _claude, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Stages = StageKind.Production }, null, AccessRule.Block)));
        var start = _vault.Current.Sentences;
        AccessRow[] rows = [.. Page(isAlone: isAlone).CanUse(), .. AgentAccessPage.Changes.Prepend(AccessActions.Read).SelectMany(action => Page(isAlone: isAlone).Doing(action))];

        foreach (var row in rows)
        {
            foreach (var answer in new[] { AccessRule.Allow, AccessRule.Block, AccessRule.Ask })
            {
                foreach (var end in new[] { null, AccessEnd.AtLock })
                {
                    _vault.Keep(start);
                    var page = Page(isAlone: isAlone);
                    _vault.Keep(page.Answer(row, answer, end)(_vault.Current));
                    var after = Page(isAlone: isAlone);
                    var same = after.CanUse().Concat(AgentAccessPage.Changes.Prepend(AccessActions.Read).SelectMany(after.Doing)).FirstOrDefault(one => one.Place == row.Place && one.Actions == row.Actions && one.Kinds.SequenceEqual(row.Kinds));

                    // A place's own row goes once it only asks, as anything does.
                    Assert.True(same is null ? answer == AccessRule.Ask : same.Answer == answer, $"{Line(row)}, asked for {answer} until {end}: {(same is null ? "gone" : Line(same))}");
                }
            }
        }
    }

    [Theory]
    [InlineData(WhenItAsks.EveryTime, true)]
    [InlineData(WhenItAsks.PerProject, true)]
    [InlineData(WhenItAsks.Never, true)]
    [InlineData(WhenItAsks.EveryTime, false)]
    [InlineData(WhenItAsks.PerProject, false)]
    [InlineData(WhenItAsks.Never, false)]
    public void Each_choice_of_when_it_asks_reads_back_as_itself(WhenItAsks when, bool isAlone)
    {
        foreach (var before in new[] { WhenItAsks.EveryTime, WhenItAsks.PerProject, WhenItAsks.Never })
        {
            _vault.Keep(Page(isAlone: isAlone).Ask(before)(_vault.Current));
            _vault.Keep(Page(isAlone: isAlone).Ask(when)(_vault.Current));
            Assert.Equal(when, Page(isAlone: isAlone).When());
        }
    }

    [Fact]
    public void Not_asking_covers_using_and_making_keys_and_leaves_the_rest()
    {
        _vault.Keep(Page().Ask(WhenItAsks.Never)(_vault.Current));
        var place = _vault.Place("keypaste-services", "production");
        AgentAsk ask = new(_claude, "Claude Code", AskedFor.Command, [_production]) { In = place, What = "npm run deploy" };
        Assert.Equal(AccessRule.Allow, ask.Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Allow, (ask with { For = AskedFor.Make }).Decide(_vault.Current, _now).Answer);
        Assert.All([AskedFor.Read, AskedFor.Save, AskedFor.Rename, AskedFor.Replace, AskedFor.DeleteForever], other => Assert.Equal(AccessRule.Ask, (ask with { For = other }).Decide(_vault.Current, _now).Answer));
        Assert.Equal(AccessRule.Ask, (ask with { Keys = [_production with { Kind = new RuledType(FieldType.PrivateKey) }] }).Decide(_vault.Current, _now).Answer);
        Assert.Equal("Private keys and passkeys: Asks", Line(Page().CanUse()[^1]));
    }

    [Fact]
    public void Choosing_when_it_asks_keeps_a_never_for_one_project()
    {
        var place = _vault.Place("shopfront", "dev");
        _vault.Keep(Page().Add(new AccessPlace { Vault = _vault.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) }, AccessRule.Block, null)(_vault.Current));
        _vault.Keep(Page().Ask(WhenItAsks.Never)(_vault.Current));
        Assert.Equal("shopfront dev: Never", Line(Page().CanUse()[0]));
    }

    [Fact]
    public void What_it_sees_reads_back_and_is_what_the_engine_shows()
    {
        var services = _vault.Place("keypaste-services", "dev").ProjectId;
        var ids = (params string[] all) => (IReadOnlySet<string>)new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
        (SeenChoice Choice, string Words, bool Key, bool Login)[] choices =
        [
            (SeenChoice.Everything, "All items", true, true),
            (SeenChoice.EveryProject, "All projects", true, false),
            (new SeenChoice(SeenKind.Projects, false, ids(services), ids(), ids()), "1 project", true, false),
            (new SeenChoice(SeenKind.Picked, false, ids(), ids(), ids(_login.Item!)), "1 item", false, true),
            (new SeenChoice(SeenKind.Picked, false, ids(), ids(), ids()), "Nothing", false, false),
        ];

        foreach (var isAlone in new[] { true, false })
        {
            foreach (var (choice, words, key, login) in choices)
            {
                _vault.Keep(Page(isAlone: isAlone).See(choice)(_vault.Current));
                var read = SeenChoice.Of(_vault.Current, _claude);
                Assert.Equal(words, read.Words());
                Assert.Equal(choice.Kind, read.Kind);
                Assert.Equal(key, Sees(_database));
                Assert.Equal(login, Sees(_login));
            }
        }

        bool Sees(AskedKey item) => _vault.Current.Request(_claude, AccessActions.Commands, item.Item!, item.Field, item.Kind)!.Sees(_now).Sight == Sight.Shown;
    }

    [Fact]
    public void An_agent_with_settings_of_its_own_shows_only_those_and_can_drop_them()
    {
        var page = Page(_cursor, isAlone: false);
        _vault.Keep(page.Answer(page.CanUse()[1], AccessRule.Block, null)(_vault.Current));
        var own = Assert.Single(page.Overrides());
        Assert.Equal("Production: Never", Line(own));
        Assert.Equal(AccessRule.Ask, Page(isAlone: false).CanUse()[1].Answer);
        _vault.Keep(AgentAccessPage.Remove(own)(_vault.Current));
        Assert.Empty(page.Overrides());
    }

    [Fact]
    public void When_it_may_suggest_is_kept_for_who_it_is_set_for()
    {
        _vault.Keep(Page(_cursor, isAlone: false).Suggest(SuggestWhen.Never)(_vault.Current));
        Assert.Equal(SuggestWhen.Never, _vault.Current.Suggests(_cursor).When);
        Assert.Equal(SuggestWhen.BroughtUp, _vault.Current.Suggests(_claude).When);
        Assert.Equal(1, Page(_cursor, isAlone: false).OverrideCount);
    }

    [Fact]
    public void What_it_sees_and_may_suggest_can_follow_all_agents_again()
    {
        var page = Page(_cursor, isAlone: false);
        _vault.Keep(page.See(SeenChoice.Everything)(_vault.Current));
        _vault.Keep(page.Suggest(SuggestWhen.Never)(_vault.Current));
        Assert.Equal(2, page.OverrideCount);
        _vault.Keep(page.FollowSight()(_vault.Current));
        Assert.True(SeenChoice.Of(_vault.Current, _cursor).IsSame(SeenChoice.EveryProject));
        _vault.Keep(page.FollowSuggest()(_vault.Current));
        Assert.Equal(SuggestWhen.BroughtUp, _vault.Current.Suggests(_cursor).When);
        Assert.Equal(0, page.OverrideCount);
    }

    [Fact]
    public void The_page_of_all_agents_changes_what_every_agent_gets_but_one_with_its_own()
    {
        var all = Page(Who.AllAgents);
        var cursor = Page(_cursor, isAlone: false);
        _vault.Keep(cursor.Answer(cursor.CanUse()[0], AccessRule.Block, null)(_vault.Current));
        _vault.Keep(all.Answer(all.CanUse()[0], AccessRule.Allow, null)(_vault.Current));
        Assert.Equal(AccessRule.Allow, Page(isAlone: false).CanUse()[0].Answer);
        Assert.Equal(AccessRule.Block, cursor.CanUse()[0].Answer);
        Assert.Equal("Development: Without asking until you remove it", Line(all.CanUse()[0]));
    }
}
