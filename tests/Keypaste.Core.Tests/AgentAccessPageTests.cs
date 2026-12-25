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

    public static TheoryData<string, bool> Vaults()
    {
        TheoryData<string, bool> all = [];

        foreach (var name in new[] { "nothing", "never on use and reading", "never on edit and delete", "never on secrets", "never on everything", "never on private keys", "project yes with production never", "without asking", "one item" })
        {
            all.Add(name, true);
            all.Add(name, false);
        }

        return all;
    }

    /// <summary>Whatever is set, an answer chosen on a row changes what the engine answers for what the row names and for nothing else, and the row then says that answer or what gets another.</summary>
    [Theory]
    [MemberData(nameof(Vaults))]
    public void An_answer_changes_only_what_its_row_names_and_every_row_says_what_the_engine_answers(string vault, bool isAlone)
    {
        _vault.Keep(Page(isAlone: isAlone).See(SeenChoice.Everything)(_vault.Current));
        Set(vault);
        var start = _vault.Current.Sentences;
        var before = Decisions();
        List<string> wrong = [.. Rows(isAlone).SelectMany(row => Untrue(row, isAlone))];

        foreach (var row in Rows(isAlone))
        {
            foreach (var answer in new[] { AccessRule.Allow, AccessRule.Ask, AccessRule.Block })
            {
                foreach (var end in new[] { null, AccessEnd.AtLock })
                {
                    _vault.Keep(start);
                    _vault.Keep(Page(isAlone: isAlone).Answer(row, answer, end)(_vault.Current));
                    var after = Decisions();
                    wrong.AddRange(after.Where(one => one.Value != before[one.Key] && !Names(row, one.Key, withMaking: true)).Select(one => $"{Line(row)} to {answer} {(end is null ? "lasting" : "until lock")} changed {one.Key} from {before[one.Key]} to {one.Value}"));
                    wrong.AddRange(Rows(isAlone).SelectMany(one => Untrue(one, isAlone)).Select(one => $"after {Line(row)} to {answer} {(end is null ? "lasting" : "until lock")}: {one}"));
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count}:\n{string.Join('\n', wrong.Distinct().Take(40))}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_projects_row_says_which_environment_gets_another_answer(bool isAlone)
    {
        Set("project yes with production never");
        var row = Page(isAlone: isAlone).CanUse()[0];
        Assert.Equal((AccessRule.Allow, "except keypaste-services production"), (row.Answer, row.Except));
    }

    [Fact]
    public void Private_keys_say_where_the_engine_refuses_them()
    {
        Set("without asking");
        _vault.Keep(Page().Answer(Page().CanUse()[^1], AccessRule.Allow, null)(_vault.Current));
        Say(_claude, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Stages = StageKind.Production }, new RuledType(FieldType.PrivateKey), AccessRule.Block);
        var row = Page().CanUse()[^1];
        Assert.Equal((AccessRule.Allow, "except production"), (row.Answer, row.Except));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_never_for_a_kind_of_value_has_a_row_and_is_lifted_there(bool isAlone)
    {
        Set("never on secrets", isAlone ? Who.AllAgents : _claude);
        var page = Page(isAlone: isAlone);
        var row = page.CanUse()[0];
        Assert.Equal("Secrets: Never", Line(row));
        Assert.Contains(page.Doing(AccessActions.Read), one => Line(one) == "Secrets: Never");
        Assert.All(page.CanUse().Where(one => one.Kinds.Count == 0), one => Assert.Equal("except secrets", one.Except));
        _vault.Keep(page.Answer(row, AccessRule.Allow, null)(_vault.Current));
        Assert.Equal(AccessRule.Allow, Decisions()[new Probe("dev", AccessActions.Commands, FieldType.Secret)]);
        Assert.Equal(AccessRule.Block, Decisions()[new Probe("dev", AccessActions.Read, FieldType.Secret)]);
        _vault.Keep(AgentAccessPage.Remove(Page(isAlone: isAlone).CanUse()[0])(_vault.Current));
        Assert.Equal(AccessRule.Ask, Decisions()[new Probe("dev", AccessActions.Commands, FieldType.Secret)]);
    }

    private sealed record Probe(string At, AccessActions Action, FieldType Kind)
    {
        public override string ToString() => $"{At} {Action} {Kind}";
    }

    private AccessPlace In(string environment, bool isWhole = false)
    {
        var place = _vault.Place("keypaste-services", environment);
        return new AccessPlace { Vault = _vault.Current.Vault, Project = place.ProjectId, Stage = isWhole ? null : place.EnvironmentId, Names = new ProjectNames(place.Project, isWhole ? null : place.Environment) };
    }

    private void Say(Who by, AccessActions actions, AccessPlace place, RuledType? kind, AccessRule answer) =>
        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), by, actions, place, kind, answer)));

    private void Set(string name, Who? by = null)
    {
        const AccessActions ruled = AccessActions.Read | AccessActions.Use;
        AccessPlace all = new() { Vault = _vault.Current.Vault };
        var mine = by ?? _claude;

        switch (name)
        {
            case "never on use and reading":
                Say(mine, ruled, In("dev"), null, AccessRule.Block);
                break;
            case "never on edit and delete":
                Say(mine, AccessActions.Edit | AccessActions.DeleteForever, In("dev"), null, AccessRule.Block);
                break;
            case "never on secrets":
                Say(mine, ruled, all, new RuledType(FieldType.Secret), AccessRule.Block);
                break;
            case "never on everything":
                Say(mine, ruled, all, null, AccessRule.Block);
                break;
            case "never on private keys":
                Say(mine, ruled, all, new RuledType(FieldType.PrivateKey), AccessRule.Block);
                break;
            case "project yes with production never":
                Say(Who.AllAgents, AccessActions.Use, all with { Stages = StageKind.Production }, null, AccessRule.Block);
                Say(mine, AccessActions.Use | AccessActions.Make, In("dev", isWhole: true), null, AccessRule.Allow);
                break;
            case "without asking":
                Say(mine, AccessActions.Use | AccessActions.Make, all with { InSight = true }, null, AccessRule.Allow);
                break;
            case "one item":
                Say(mine, ruled, all with { Item = _production.Item }, null, AccessRule.Allow);
                break;
        }
    }

    private Dictionary<Probe, AccessRule> Decisions() => (
        from at in new (string Name, AskedKey Key, string? Environment)[] { ("dev", _database, "dev"), ("production", _production, "production"), ("login", _login, null) }
        from action in new[] { AccessActions.Commands, AccessActions.WebRequests, AccessActions.Read }.Concat(AgentAccessPage.Changes)
        from kind in new[] { FieldType.Secret, FieldType.Text, FieldType.PrivateKey, FieldType.Passkey }
        select (Probe: new Probe(at.Name, action, kind), _vault.Current.Request(_claude, action, at.Key.Item!, at.Key.Field, new RuledType(kind))!.Decide(_now).Answer))
        .ToDictionary(one => one.Probe, one => one.Answer);

    private List<AccessRow> Rows(bool isAlone) =>
    [
        .. Page(isAlone: isAlone).CanUse(),
        .. AgentAccessPage.Changes.Prepend(AccessActions.Read).SelectMany(action => Page(isAlone: isAlone).Doing(action)),
        .. Page(isAlone: isAlone).Overrides(),
    ];

    // Making goes with using, so a change of the one may move the other.
    private bool Names(AccessRow row, Probe probe, bool withMaking)
    {
        var place = row.Place;
        return ((row.Actions & probe.Action) != 0 || (withMaking && probe.Action == AccessActions.Make && row.Actions == AccessActions.Use))
            && (row.Kinds.Count == 0 || row.Kinds.Any(kind => kind.Type == probe.Kind))
            && (place.Item is null || (string.Equals(place.Item, _production.Item, StringComparison.OrdinalIgnoreCase) && probe.At == "production"))
            && (place.Project is null || (probe.At != "login" && place.Project == _vault.Place("keypaste-services", "dev").ProjectId))
            && (place.Stage is null || place.Stage == (probe.At == "login" ? null : _vault.Place("keypaste-services", probe.At).EnvironmentId))
            && (place.Stages is null || probe.At == (place.Stages == StageKind.Production ? "production" : "dev"))
            && (!place.InSight || row.Actions != AccessActions.Use || row.Kinds.Count > 0 || probe.At == "login");
    }

    // A row is untrue where the engine gives something it names another answer, and neither it nor a more exact row says so.
    private IEnumerable<string> Untrue(AccessRow row, bool isAlone)
    {
        var rows = Rows(isAlone);
        return row.FollowsUse || row.Except.Length > 0 ? [] : Decisions()
            .Where(one => Names(row, one.Key, withMaking: false) && one.Value != row.Answer)
            .Where(one => row.Kinds.Count > 0 || one.Key.Kind is not (FieldType.PrivateKey or FieldType.Passkey))
            .Where(one => !rows.Exists(other => (other.Place != row.Place || !other.Kinds.SequenceEqual(row.Kinds)) && Names(other, one.Key, withMaking: true) && (other.Answer == one.Value || other.Except.Length > 0)))
            .Select(one => $"{Line(row)}, but {one.Key} gets {one.Value}");
    }

    /// <summary>What is said of one item stays as it is whatever is chosen for what it is in.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_items_own_answer_outlives_every_wider_one(bool isAlone)
    {
        Set("one item");
        var start = _vault.Current.Sentences;
        var rows = Page(isAlone: isAlone).CanUse();

        foreach (var row in rows.Where(row => row.Place.Item is null && row.Kinds.Count == 0))
        {
            foreach (var answer in new[] { AccessRule.Ask, AccessRule.Block, AccessRule.Allow })
            {
                _vault.Keep(start);
                _vault.Keep(Page(isAlone: isAlone).Answer(row, answer, null)(_vault.Current));
                Assert.Equal(AccessRule.Allow, Decisions()[new Probe("production", AccessActions.Commands, FieldType.Secret)]);
                Assert.Equal(AccessRule.Allow, Decisions()[new Probe("production", AccessActions.Read, FieldType.Secret)]);
                Assert.Equal(Line(rows[0]), Line(Page(isAlone: isAlone).CanUse()[0]));
                Assert.Single(Page(isAlone: isAlone).CanUse(), one => one.Place.Item is not null);
            }
        }
    }
}
