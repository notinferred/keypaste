using Keypaste.Core.Agents;
using Keypaste.Core.Upgrades;
using Keypaste.Messages.Requests;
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
    private readonly AskedKey _shopfront;
    private readonly AskedKey _card;

    public AgentAccessPageTests()
    {
        _database = _vault.Key("keypaste-services", "dev", "DATABASE_URL");
        _production = _vault.Key("keypaste-services", "production", "DATABASE_URL");
        _shopfront = _vault.Key("shopfront", "dev", "PORT");
        _login = _vault.Login("Work", "Northwind");
        _card = _vault.Login("Work", "Contoso card");
        Assert.True(_vault.Vault.SetKind(new EntryName("Work", "Contoso card"), ItemKind.Card));
        Assert.True(_vault.Vault.AddField(new EntryName("Work", "Contoso card"), new FieldWrite("Number", "made up")));
        Assert.True(_vault.Vault.AddField(new EntryName("Work", "Northwind"), new FieldWrite("Recovery", "made up")));
        _vault.Keep(_vault.Current.Sentences);
    }

    public void Dispose() => _vault.Dispose();

    private AgentAccessPage Page(Who? who = null, bool isAlone = true) => new(_vault, who ?? _claude, isAlone, _now, _ => "Northwind");

    private static string Line(AccessRow row) => $"{Word.Join(row.Name)}: {row.AnswerWords} {row.EndWords(_now)}".TrimEnd();

    [Fact]
    public void Nothing_is_set_before_the_person_sets_it()
    {
        Assert.Equal(["Development: Asks once", "Production: Asks once", "Everything else: Asks", "Private keys and passkeys: Asks"], Page().CanUse().Select(Line));
        Assert.Equal(["Read values into the conversation: Asks", "Private keys, passkeys and setup keys: Never"], Page().Doing(AccessActions.Read).Select(Line));
        Assert.Equal(["Save keys it was given: Asks", "Move to Trash: Asks", "Delete forever: Asks"], AgentAccessPage.Changes.Select(action => Line(Assert.Single(Page().Doing(action)))));
        Assert.Equal(WhenItAsks.PerProject, Page().When());
        Assert.Equal("All projects", SeenChoice.Of(_vault.Current, _claude).Words());
    }

    /// <summary>What a Block on a kind of field became has a row of its own, and an answer for all reading leaves it.</summary>
    [Fact]
    public void A_never_from_an_earlier_block_is_a_row_and_only_its_own_row_ends_it()
    {
        Convert(new EarlierRule(null, EarlierCategory.Variable, AccessRule.Block), new EarlierRule(null, EarlierCategory.Password, AccessRule.Block));
        Assert.Equal(["Project keys: Never", "Passwords: Never"], Page().CanUse().Where(row => row.Place.Fields is not null).Select(Line));
        Assert.Equal(["Project keys: Never", "Passwords: Never"], Page().Doing(AccessActions.Read).Where(row => row.Place.Fields is not null).Select(Line));

        var reading = Page().Doing(AccessActions.Read);
        _vault.Keep(Page().Answer(reading[0], AccessRule.Ask, null)(_vault.Current));
        Assert.Equal(AccessRule.Block, new AgentAsk(_claude, "Claude Code", AskedFor.Read, [_database]).Decide(_vault.Current, _now).Answer);

        _vault.Keep(Page().Answer(reading.Single(row => row.Place.Fields == FieldGroup.ProjectKeys), AccessRule.Ask, null)(_vault.Current));
        Assert.Equal(AccessRule.Ask, new AgentAsk(_claude, "Claude Code", AskedFor.Read, [_database]).Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Block, new AgentAsk(_claude, "Claude Code", AskedFor.Command, [_database]) { In = _vault.Place("keypaste-services", "dev"), What = "npm run x" }.Decide(_vault.Current, _now).Answer);
    }

    /// <summary>Each row that a Never for a group of fields cuts into names the group, whatever its own answer is.</summary>
    [Fact]
    public void Each_row_names_the_fields_a_never_on_the_page_takes_from_it()
    {
        ConvertFor(canRun: true, new EarlierRule(null, EarlierCategory.Variable, AccessRule.Block), new EarlierRule(null, EarlierCategory.Password, AccessRule.Block));

        Assert.Equal(
            ["Development: Asks once, except passwords and project keys", "Production: Asks once, except passwords and project keys", "Everything else: Asks, except passwords"],
            Page().CanUse().Where(row => row is { IsGeneral: true, Place.Stages: not null }).Select(row => $"{Line(row)}, {row.Except}"));
    }

    /// <summary>A yes beside a never for a kind of field names the fields it leaves out, for an item and for all of an environment.</summary>
    [Fact]
    public void A_yes_names_the_fields_a_never_from_an_earlier_block_keeps()
    {
        Convert(new EarlierRule(null, EarlierCategory.Variable, AccessRule.Block));
        _vault.Keep(Page().Add(new AccessPlace { Vault = _vault.Current.Vault, Item = _production.Item }, AccessRule.Allow, null)(_vault.Current));
        Assert.Contains("project keys", Page().CanUse().Single(row => row.Place.Item is not null).Except, StringComparison.Ordinal);

        var development = Page().CanUse().Single(row => row is { IsGeneral: true, Place.Stages: StageKind.Development });
        _vault.Keep(Page().Answer(development, AccessRule.Allow, null)(_vault.Current));
        development = Page().CanUse().Single(row => row is { IsGeneral: true, Place.Stages: StageKind.Development });
        Assert.Equal(AccessRule.Allow, development.Answer);
        Assert.Equal("except project keys", development.Except);
        Assert.Equal(["Project keys: Never"], Page().CanUse().Where(row => row.Place.Fields is not null).Select(Line));
    }

    /// <summary>An item whose title another item has is named with its folder on its row, and only then; with a field, before it.</summary>
    [Fact]
    public void A_row_names_the_folder_of_an_item_whose_title_another_has()
    {
        AccessPlace item = new() { Vault = _vault.Current.Vault, Item = _login.Item };
        _vault.Keep(Page().Add(item, AccessRule.Allow, null)(_vault.Current));
        Assert.Equal("Northwind: Without asking until you remove it", Row(place => place.Field is null));

        _vault.Login("Personal", "northwind");
        Assert.Equal("Northwind in Work: Without asking until you remove it", Row(place => place.Field is null));

        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use, item with { Field = RequestSubject.OfField("Recovery") }, null, AccessRule.Block)));
        Assert.Equal("Northwind in Work, Recovery: Never", Row(place => place.Field is not null));

        string Row(Func<AccessPlace, bool> isIt) => Line(Page().CanUse().Single(row => row.Place.Item is not null && isIt(row.Place)));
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

    /// <summary>Asks on the row every page has is what holds without an answer, so after a never and back a mark "not secret" is an answer again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_never_and_back_to_asks_a_key_marked_not_secret_is_read_without_asking(bool isAlone)
    {
        AgentAsk marked = new(_claude, "Claude Code", AskedFor.Read, [_production with { IsNotSecret = true }]) { In = _vault.Place("keypaste-services", "production") };
        AgentAccessPage AllAgents() => Page(isAlone ? _claude : Who.AllAgents, isAlone);
        Assert.Equal(AccessRule.Allow, marked.Decide(_vault.Current, _now).Answer);

        _vault.Keep(AllAgents().Answer(AllAgents().Doing(AccessActions.Read)[0], AccessRule.Block, null)(_vault.Current));
        Assert.Equal(AccessRule.Block, marked.Decide(_vault.Current, _now).Answer);

        _vault.Keep(AllAgents().Answer(AllAgents().Doing(AccessActions.Read)[0], AccessRule.Ask, null)(_vault.Current));
        Assert.Equal(AccessRule.Allow, marked.Decide(_vault.Current, _now).Answer);
    }

    /// <summary>An Asks the person adds for a place wins over the mark there and nowhere else.</summary>
    [Fact]
    public void An_added_asks_on_production_asks_about_a_key_marked_not_secret_there()
    {
        var place = _vault.Place("keypaste-services", "production");
        AgentAsk Marked(AskedKey key, string stage) => new(_claude, "Claude Code", AskedFor.Read, [key with { IsNotSecret = true }]) { In = _vault.Place("keypaste-services", stage) };

        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = _vault.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) }, null, AccessRule.Ask)));

        Assert.Equal(AccessRule.Ask, Marked(_production, "production").Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Allow, Marked(_database, "dev").Decide(_vault.Current, _now).Answer);
    }

    [Fact]
    public void Not_asking_covers_using_keys_and_leaves_the_rest()
    {
        _vault.Keep(Page().Ask(WhenItAsks.Never)(_vault.Current));
        var place = _vault.Place("keypaste-services", "production");
        AgentAsk ask = new(_claude, "Claude Code", AskedFor.Command, [_production]) { In = place, What = "npm run deploy" };
        Assert.Equal(AccessRule.Allow, ask.Decide(_vault.Current, _now).Answer);
        Assert.All([AskedFor.Read, AskedFor.Add, AskedFor.Save, AskedFor.Expire, AskedFor.DeleteForever], other => Assert.Equal(AccessRule.Ask, (ask with { For = other }).Decide(_vault.Current, _now).Answer));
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
        _vault.Keep(page.Remove(own)(_vault.Current));
        Assert.Empty(page.Overrides());
    }

    [Fact]
    public void When_it_may_suggest_is_kept_for_who_it_is_set_for()
    {
        _vault.Keep(Page(_cursor, isAlone: false).Suggest(SuggestWhen.Never)(_vault.Current));
        Assert.Equal(SuggestWhen.Never, _vault.Current.Suggests(_cursor).When);
        Assert.Equal(SuggestWhen.BroughtUp, _vault.Current.Suggests(_claude).When);

        // No row says it until an agent can suggest one.
        Assert.Equal(0, Page(_cursor, isAlone: false).OverrideCount);
    }

    [Fact]
    public void How_many_values_it_may_ask_for_at_once_is_kept_for_who_it_is_set_for_and_can_follow_all_agents_again()
    {
        _vault.Keep(Page(_cursor, isAlone: false).AskTogether(6)(_vault.Current));
        _vault.Keep(Page(Who.AllAgents).AskTogether(2)(_vault.Current));
        var page = Page(_cursor, isAlone: false);
        Assert.Equal((6, true, 1), (page.MostTogether, page.HasOwnTogether, page.OverrideCount));
        Assert.Equal((2, false, 0), (Page(isAlone: false).MostTogether, Page(isAlone: false).HasOwnTogether, Page(isAlone: false).OverrideCount));

        _vault.Keep(page.AskTogether(3)(_vault.Current));
        Assert.Equal(2, _vault.Current.Sentences.Together.Count);
        _vault.Keep(page.FollowTogether()(_vault.Current));
        Assert.Equal((2, 0), (page.MostTogether, page.OverrideCount));

        // The only agent's page sets it for all agents.
        _vault.Keep(Page().AskTogether(5)(_vault.Current));
        Assert.Equal((Who.AllAgents, 5), (Assert.Single(_vault.Current.Sentences.Together).Who, Page(_cursor, isAlone: false).MostTogether));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.AskTogether(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.AskTogether(SetRequestRules.MaximumFields + 1));
    }

    [Fact]
    public void What_it_sees_and_may_suggest_can_follow_all_agents_again()
    {
        var page = Page(_cursor, isAlone: false);
        _vault.Keep(page.See(SeenChoice.Everything)(_vault.Current));
        _vault.Keep(page.Suggest(SuggestWhen.Never)(_vault.Current));
        Assert.Equal(1, page.OverrideCount);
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

        foreach (var name in new[]
        {
            "nothing", "never on use and reading", "never on edit and delete", "never on secrets", "never on everything", "never on private keys", "private keys held back", "project yes with production never",
            "without asking", "one item", "yes for an environment", "yes for one key", "yes for all agents", "one field", "no commands", "web requests only", "no new secrets", "converted rules", "converted agent", "converted passwords", "converted custom fields", "converted cards", "converted everything",
        })
        {
            all.Add(name, true);
            all.Add(name, false);
        }

        return all;
    }

    /// <summary>
    /// Whatever is set, each change the page offers gives the answer to all it names or says what doesn't get it, changes nothing else for
    /// any agent, and leaves every row saying what the engine answers.
    /// </summary>
    [Theory]
    [MemberData(nameof(Vaults))]
    public void Each_change_takes_effect_for_what_it_names_and_nothing_else_and_every_row_is_true(string vault, bool isAlone)
    {
        _vault.Keep(Page(isAlone: isAlone).See(SeenChoice.Everything)(_vault.Current));
        Set(vault);
        var start = _vault.Current.Sentences;
        List<string> wrong = [.. Untrue(Rows(isAlone))];

        foreach (var change in Changes(isAlone))
        {
            _vault.Keep(start);
            wrong.AddRange(Wrong(change, isAlone));
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count}:\n{string.Join('\n', wrong.Distinct().Take(40))}");
    }

    /// <summary>The same after any few changes and card yeses one after another.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void Changes_one_after_another_each_do_what_they_name(int seed, bool isAlone)
    {
        Random random = new(seed);
        var names = Vaults().Select(row => (string)row.Data.Item1).Distinct().ToArray();
        _vault.Keep(Page(isAlone: isAlone).See(SeenChoice.Everything)(_vault.Current));
        var empty = _vault.Current.Sentences;
        List<string> wrong = [];

        for (var round = 0; round < 25; round++)
        {
            _vault.Keep(empty);
            List<string> done = [];

            for (var step = 0; step < 5; step++)
            {
                if (random.Next(3) == 0)
                {
                    done.Add(names[random.Next(names.Length)]);
                    Set(done[^1], random.Next(2) == 0 && isAlone ? Who.AllAgents : null);
                    wrong.AddRange(Untrue(Rows(isAlone)).Select(one => $"{string.Join(", ", done)}: {one}"));
                }
                else
                {
                    var changes = Changes(isAlone);
                    var change = changes[random.Next(changes.Count)];
                    wrong.AddRange(Wrong(change, isAlone).Select(one => $"{string.Join(", ", done)}: {one}"));
                    done.Add(change.Name);
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count}:\n{string.Join('\n', wrong.Distinct().Take(40))}");
    }

    [Fact]
    public void Nothing_is_written_until_the_person_says_which_vault_it_is()
    {
        var known = Assert.Single(_vault.Current.Sentences.Vaults);
        _vault.Keep(_vault.Current.Sentences with { Vaults = [known with { Root = "another" }] });
        var page = Page();
        Assert.False(page.CanChange);
        var kept = _vault.Current.Sentences;
        Assert.All(page.CanUse(), row => Assert.Same(kept, page.Answer(row, AccessRule.Block, null)(_vault.Current)));
        Assert.Same(kept, page.Ask(WhenItAsks.Never)(_vault.Current));
        Assert.Same(kept, page.Add(new AccessPlace { Item = _login.Item }, AccessRule.Block, null)(_vault.Current));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_projects_row_says_which_environment_gets_another_answer(bool isAlone)
    {
        Set("project yes with production never");
        var row = Page(isAlone: isAlone).CanUse()[0];
        Assert.Equal((AccessRule.Allow, "except production"), (row.Answer, row.Except));
    }

    [Fact]
    public void Private_keys_refused_in_one_place_have_a_row_that_says_so()
    {
        Set("without asking");
        _vault.Keep(Page().Answer(Page().CanUse()[^1], AccessRule.Allow, null)(_vault.Current));
        Say(_claude, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Stages = StageKind.Production }, new RuledType(FieldType.PrivateKey), AccessRule.Block);
        Assert.Equal(["Production, private keys: Never", "Private keys and passkeys: Without asking until you remove it"], new[] { Page().CanUse()[0], Page().CanUse()[^1] }.Select(Line));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_place_set_to_ask_holds_back_private_keys_there_and_their_row_says_so(bool isAlone)
    {
        _vault.Keep(Page(isAlone: isAlone).See(SeenChoice.Everything)(_vault.Current));
        _vault.Keep(Page(isAlone: isAlone).Answer(Page(isAlone: isAlone).CanUse()[^1], AccessRule.Allow, null)(_vault.Current));
        Assert.Equal(AccessRule.Allow, Decisions()[new Probe("login", AccessActions.Commands, FieldType.PrivateKey)]);
        _vault.Keep(Page(isAlone: isAlone).Add(new AccessPlace { Vault = _vault.Current.Vault, Item = _login.Item }, AccessRule.Ask, null)(_vault.Current));
        Assert.Equal(AccessRule.Ask, Decisions()[new Probe("login", AccessActions.Commands, FieldType.PrivateKey)]);
        Assert.Equal(AccessRule.Allow, Decisions()[new Probe("dev", AccessActions.Commands, FieldType.PrivateKey)]);
        Assert.Equal((AccessRule.Allow, "except Northwind"), (Page(isAlone: isAlone).CanUse()[^1].Answer, Page(isAlone: isAlone).CanUse()[^1].Except));
    }

    /// <summary>When it asks says nothing of private keys, so a never on everything goes on refusing them.</summary>
    [Theory]
    [InlineData(true, WhenItAsks.EveryTime)]
    [InlineData(true, WhenItAsks.PerProject)]
    [InlineData(true, WhenItAsks.Never)]
    [InlineData(false, WhenItAsks.EveryTime)]
    [InlineData(false, WhenItAsks.PerProject)]
    [InlineData(false, WhenItAsks.Never)]
    public void When_it_asks_lifts_no_never_on_private_keys(bool isAlone, WhenItAsks when)
    {
        _vault.Keep(Page(isAlone: isAlone).See(SeenChoice.Everything)(_vault.Current));
        Set("never on everything", isAlone ? Who.AllAgents : _claude);
        _vault.Keep(Page(isAlone: isAlone).Ask(when)(_vault.Current));
        Assert.Equal(when, Page(isAlone: isAlone).When());
        Assert.All(Spots, at => Assert.Equal(AccessRule.Block, Decisions()[new Probe(at.Name, AccessActions.Commands, FieldType.PrivateKey)]));
    }

    /// <summary>Each Block keypaste 1.0.2 had is a row in its own words, and each can be lifted there, for using and for reading apart.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_never_carried_over_has_a_row_and_is_lifted_there(bool isAlone)
    {
        _vault.Keep(Page(isAlone: isAlone).See(SeenChoice.Everything)(_vault.Current));
        ConvertFor(canRun: true, [.. Enum.GetValues<EarlierCategory>().Select(category => new EarlierRule(isAlone ? null : _claude.Name, category, AccessRule.Block))]);
        string[] groups = ["Passwords", "Custom fields", "Project keys", "Card fields", "Identity fields"];
        Assert.Equal(groups.Select(name => $"{name}: Never"), Given(AccessActions.Use).Take(5).Select(Line));
        Assert.Equal("Development: Asks once", Line(Page(isAlone: isAlone).CanUse().Single(row => Word.Join(row.Name) == "Development")));

        foreach (var action in new[] { AccessActions.Use, AccessActions.Read })
        {
            while (Given(action) is [var row, ..])
            {
                _vault.Keep(Page(isAlone: isAlone).Answer(row, AccessRule.Ask, null)(_vault.Current));
                Assert.DoesNotContain(Given(action), one => one.Key == row.Key);
                Assert.Empty(Untrue(Rows(isAlone)));
            }
        }

        Assert.All(Decisions().Where(one => one.Key.Action == AccessActions.Commands), one => Assert.Equal(AccessRule.Ask, one.Value));

        List<AccessRow> Given(AccessActions action) => [.. (action == AccessActions.Use ? Page(isAlone: isAlone).CanUse() : Page(isAlone: isAlone).Doing(action)).Where(row => row.IsOwn && row.Answer == AccessRule.Block)];
    }

    [Fact]
    public void An_agents_own_never_for_a_group_of_fields_is_named_on_its_page()
    {
        Convert(new EarlierRule(_claude.Name, EarlierCategory.Password, AccessRule.Block));
        Assert.Equal(["Passwords: Never", "Everything: Never", "Read values into the conversation for passwords: Never"], Page(isAlone: false).Overrides().Select(Line).Take(3));
        Assert.Equal(WhenItAsks.Picked, Page(isAlone: false).When());
    }

    /// <summary>The Never rows say what they hold back, so the row for private keys repeats it only once those are allowed.</summary>
    [Fact]
    public void The_row_for_private_keys_names_a_nevers_fields_only_once_it_allows()
    {
        ConvertFor(canRun: true, new EarlierRule(null, EarlierCategory.Password, AccessRule.Block), new EarlierRule(null, EarlierCategory.Card, AccessRule.Block));
        Assert.Equal((AccessRule.Ask, string.Empty), (Page().CanUse()[^1].Answer, Page().CanUse()[^1].Except));
        Assert.Contains("passwords", Page().CanUse().Single(row => row is { IsGeneral: true, Place.Stages: StageKind.Development }).Except, StringComparison.Ordinal);

        _vault.Keep(Page().See(SeenChoice.Everything)(_vault.Current));
        _vault.Keep(Page().Answer(Page().CanUse()[^1], AccessRule.Allow, null)(_vault.Current));
        Assert.Equal((AccessRule.Allow, "except passwords and card fields"), (Page().CanUse()[^1].Answer, Page().CanUse()[^1].Except));
    }

    /// <summary>A yes from a page is for commands alone, and what it asks or refuses is for a web request too, which no row speaks of.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_yes_to_use_keys_is_for_commands_and_an_ask_or_never_for_any_way(bool isAlone)
    {
        _vault.Keep(Page(isAlone: isAlone).See(SeenChoice.Everything)(_vault.Current));
        _vault.Keep(Page(isAlone: isAlone).Ask(WhenItAsks.Never)(_vault.Current));
        _vault.Keep(Page(isAlone: isAlone).Answer(Page(isAlone: isAlone).CanUse()[^1], AccessRule.Allow, null)(_vault.Current));
        _vault.Keep(Page(isAlone: isAlone).Add(In("dev"), AccessRule.Allow, null)(_vault.Current));
        _vault.Keep(Page(isAlone: isAlone).Add(In("production"), AccessRule.Block, null)(_vault.Current));

        var said = _vault.Current.Sentences.Access.Where(sentence => !sentence.IsDefault).ToList();
        Assert.All(said, sentence => Assert.Equal(sentence.Answer == AccessRule.Allow ? AccessActions.Commands : AccessActions.Use, sentence.Actions));
        Assert.Equal((4, 1), (said.Count(sentence => sentence.Answer == AccessRule.Allow), said.Count(sentence => sentence.Answer == AccessRule.Block)));
        Assert.Equal(WhenItAsks.Never, Page(isAlone: isAlone).When());
        Assert.All(Page(isAlone: isAlone).CanUse().Where(row => row.Answer == AccessRule.Allow), row => Assert.DoesNotContain("web", row.Except, StringComparison.Ordinal));
        Assert.Equal((AccessRule.Ask, AccessRule.Block), (Web("dev"), Web("production")));

        AccessRule Web(string environment) => Request(_claude, Spots.Single(spot => spot.Name == environment), AccessActions.WebRequests, new RuledType(FieldType.Secret)).Decide(_now).Answer;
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
        _vault.Keep(page.Remove(Page(isAlone: isAlone).CanUse()[0])(_vault.Current));
        Assert.Equal(AccessRule.Ask, Decisions()[new Probe("dev", AccessActions.Commands, FieldType.Secret)]);
    }

    private sealed record Probe(string At, AccessActions Action, FieldType Kind)
    {
        public override string ToString() => $"{At} {Action} {Kind}";
    }

    // Where a probe is: an item, one of its fields, or a place something is to be made in.
    private sealed record Spot(string Name, AskedKey? Key, string? Project, string? Environment)
    {
        internal string? Field { get; init; }

        internal string FieldName => Field ?? Key?.Field.Name ?? "password";
    }

    private Spot[] Spots =>
    [
        new("dev", _database, "keypaste-services", "dev"),
        new("production", _production, "keypaste-services", "production"),
        new("shopfront", _shopfront, "shopfront", "dev"),
        new("login", _login, null, null),
        new("username", _login, null, null) { Field = "username" },
        new("added", null, "keypaste-services", "added-later"),
        new("loose", null, null, null),
        new("added key", null, "keypaste-services", "added-later") { Field = "PORT" },
        new("login's own field", _login, null, null) { Field = "Recovery" },
        new("card number", _card, null, null) { Field = "Number" },
    ];

    private sealed record Change(string Name, Func<AgentAccessPage, Func<LinkedAccess, AccessSentences>> Make, Func<Probe, bool> Names, Func<Probe, bool> NamesForOthers, AccessRule Answer, string? Key)
    {
        // What a row for a narrower place says, which a wider one for a kind of value may tighten and never loosen.
        internal Func<Probe, AccessRule, bool> IsHeld { get; init; } = (_, _) => false;

        // Where a place is set to ask, private keys and passkeys that went unasked there ask too, and go unasked again with it.
        internal Func<Probe, bool> IsPlaced { get; init; } = _ => false;

        internal bool HoldsBack(Probe probe, AccessRule was, AccessRule now) => (Answer, was, now) is (AccessRule.Ask, AccessRule.Allow, AccessRule.Ask) or (AccessRule.Allow, AccessRule.Ask, AccessRule.Allow)
            && (probe.Kind is FieldType.PrivateKey or FieldType.Passkey) && IsPlaced(probe);
    }

    private List<Change> Changes(bool isAlone)
    {
        (AccessRule Answer, AccessEnd? End)[] answers = [(AccessRule.Allow, AccessEnd.AtLock), (AccessRule.Allow, null), (AccessRule.Ask, null), (AccessRule.Block, null)];
        var rows = Rows(isAlone);
        var every = rows.Where(row => row.Actions == AccessActions.Use && row.Kinds.Count == 0 && row.Place.Stages is not null).ToList();
        AccessPlace vault = new() { Vault = _vault.Current.Vault };
        (string Name, AccessPlace Place)[] added = [("dev", In("dev")), ("production", In("production")), ("the project", In("dev", isWhole: true)), ("the login", vault with { Item = _login.Item }), ("a key", vault with { Item = _production.Item })];
        return
        [
            .. from row in rows
               from one in answers
               select new Change($"{Line(row)} to {one.Answer} {(one.End is null ? "lasting" : "until lock")}", page => page.Answer(row, one.Answer, one.End), Its(row, one.Answer), ForOthers(row), one.Answer, row.Key) { IsHeld = Held(row), IsPlaced = probe => row.Kinds.Count == 0 && Names(row, probe) },
            .. from place in added
               from one in answers
               let row = new AccessRow([], AccessActions.Use, place.Place, [], _claude, one.Answer)
               select new Change($"added {place.Name} as {one.Answer}", page => page.Add(place.Place, one.Answer, one.End), Its(row with { Answer = AccessRule.Block }, one.Answer, isAdded: true), ForOthers(row), one.Answer, row.Key) { IsPlaced = probe => Names(row, probe) },
            .. from when in new[] { WhenItAsks.EveryTime, WhenItAsks.PerProject, WhenItAsks.Never }
               let answer = when == WhenItAsks.Never ? AccessRule.Allow : AccessRule.Ask
               select new Change($"asking {when}", page => page.Ask(when), probe => every.Exists(row => Its(row, answer)(probe)), probe => every.Exists(row => ForOthers(row)(probe)), answer, null),
        ];

        Func<Probe, AccessRule, bool> Held(AccessRow row) => (probe, next) => rows.Exists(other => other.IsOwn && Strictness(next) < Strictness(other.Answer) && Rank(other.Place) > Rank(row.Place) && Covers(other, probe));

        // What is said of this agent alone stands in no other agent's way.
        Func<Probe, bool> ForOthers(AccessRow row) => probe => Names(row, probe);

        // Nothing covers private keys unnamed but a never, so they move only with one.
        Func<Probe, bool> Its(AccessRow row, AccessRule answer, bool isAdded = false) => probe =>
            Names(row, probe)
            && (row.Kinds.Count > 0 || probe.Kind is not (FieldType.PrivateKey or FieldType.Passkey) || answer == AccessRule.Block || row.Answer == AccessRule.Block)
            && !rows.Exists(other => IsMoreExact(other, row) && !(isAdded && IsReplaced(other, row)) && Covers(other, probe));

        // One added for a place is for all of it, an item's fields too.
        static bool IsReplaced(AccessRow other, AccessRow row) => other.Kinds.Count == 0 && (other.Place == row.Place || (row.Place.Item is { } item && other.Place.Item == item));
    }

    private IEnumerable<string> Wrong(Change change, bool isAlone)
    {
        var (before, other) = (Decisions(_claude), Decisions(_cursor));
        var hidden = Hidden().ToList();
        _vault.Keep(change.Make(Page(isAlone: isAlone))(_vault.Current));
        var (after, others) = (Decisions(_claude), Decisions(_cursor));
        var rows = Rows(isAlone);
        var row = rows.Find(one => one.Key == change.Key);
        return
        [
            .. after.Where(one => one.Value != before[one.Key] && !change.Names(one.Key) && !change.HoldsBack(one.Key, before[one.Key], one.Value)).Select(one => $"{change.Name} moved {one.Key} from {before[one.Key]} to {one.Value}"),
            .. after.Where(one => Strictness(one.Value) < Strictness(before[one.Key]) && change.IsHeld(one.Key, one.Value)).Select(one => $"{change.Name} loosened {one.Key}, which has a row of its own, from {before[one.Key]} to {one.Value}"),
            .. others.Where(one => one.Value != other[one.Key] && (!isAlone || !change.NamesForOthers(one.Key))).Select(one => $"{change.Name} moved another agent's {one.Key} from {other[one.Key]} to {one.Value}"),
            .. after.Where(one => one.Value != change.Answer && change.Names(one.Key) && !(row?.Answer == change.Answer && Tells(row, one.Key)) && !IsSaid(rows, row, one.Key, one.Value))
                .Where(one => one.Key.Kind is not (FieldType.PrivateKey or FieldType.Passkey) || change.Answer == AccessRule.Block || row?.Kinds.Count > 0)
                .Select(one => $"{change.Name} left {one.Key} at {one.Value}, and says {(row is null ? "nothing" : Line(row) + " " + row.Except)}"),
            .. Untrue(rows).Select(one => $"after {change.Name}: {one}"),
            .. Hidden().Except(hidden).Concat(hidden.Except(Hidden())).Select(one => $"{change.Name} changed what is said of {one.Item2}, which no row shows"),
        ];

        // Making goes with using in the same sentence, whose row says both, so only what is said of making alone could change unseen.
        IEnumerable<(string, AccessActions)> Hidden() => _vault.Current.Sentences.Access
            .Select(sentence => (sentence.Id, sentence.Actions & ((sentence.Actions & AccessActions.Use) != 0 ? AccessActions.Replace : AccessActions.Make | AccessActions.Replace))).Where(one => one.Item2 != AccessActions.None);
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
            case "private keys held back":
                Say(mine, AccessActions.Use, all with { InSight = true }, new RuledType(FieldType.PrivateKey), AccessRule.Allow);
                Say(mine, AccessActions.Use, all with { InSight = true }, new RuledType(FieldType.Passkey), AccessRule.Allow);
                Say(mine, AccessActions.Use, In("dev"), null, AccessRule.Ask);
                break;
            case "project yes with production never":
                Say(Who.AllAgents, AccessActions.Use, all with { Stages = StageKind.Production }, null, AccessRule.Block);
                Say(mine, AccessActions.Use, In("dev", isWhole: true), null, AccessRule.Allow);
                break;
            case "without asking":
                Say(mine, AccessActions.Use, all with { InSight = true }, null, AccessRule.Allow);
                break;
            case "one item":
                Say(mine, ruled, all with { Item = _production.Item }, null, AccessRule.Allow);
                break;
            case "yes for an environment":
                Give(_database, "dev", YesSize.Environment);
                break;
            case "yes for one key":
                Give(_login, null, YesSize.Key);
                break;
            case "yes for all agents":
                Give(_production, "production", YesSize.Project, forAll: true);
                break;
            case "one field":
                Say(mine, ruled, all with { Item = _login.Item, Field = RequestSubject.OfField("username") }, null, AccessRule.Block);
                break;
            case "no commands":
                Say(mine, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Block);
                break;
            case "web requests only":
                Say(mine, AccessActions.WebRequests, In("dev"), null, AccessRule.Allow);
                break;
            case "no new secrets":
                Say(mine, AccessActions.Make, all with { InSight = true }, null, AccessRule.Block);
                break;
            case "converted rules":
                Convert(new(null, EarlierCategory.Variable, AccessRule.Block), new(_claude.Name, EarlierCategory.Variable, AccessRule.Ask));
                break;
            case "converted passwords":
                Convert(new(null, EarlierCategory.Password, AccessRule.Block), new(_claude.Name, EarlierCategory.Variable, AccessRule.Block));
                break;
            case "converted custom fields":
                Convert(new EarlierRule(_claude.Name, EarlierCategory.Custom, AccessRule.Block));
                break;
            case "converted cards":
                Convert(new(null, EarlierCategory.Card, AccessRule.Block), new(_claude.Name, EarlierCategory.Identity, AccessRule.Block));
                break;
            case "converted everything":
                Convert([.. Enum.GetValues<EarlierCategory>().Select(category => new EarlierRule(null, category, AccessRule.Block))]);
                break;
            case "converted agent":
                Convert(new EarlierRule(_claude.Name, EarlierCategory.Variable, AccessRule.Block));
                break;
        }
    }

    private void Give(AskedKey key, string? environment, YesSize size, bool forAll = false)
    {
        AgentAsk ask = new(_claude, "Claude Code", AskedFor.Command, [key]) { In = environment is null ? null : _vault.Place("keypaste-services", environment), What = "npm run x" };

        if (AgentYes.First(ask, _vault, _now) is { } yes && AgentYes.Sizes(ask, _vault, _now).Contains(size))
        {
            _vault.Keep(YesTerms.Of(yes with { Size = size, ForAllAgents = forAll }, _vault, _now));
        }
    }

    // What keypaste 1.0.2 would hand over, an agent that may run nothing among it.
    private void Convert(params EarlierRule[] rules) => ConvertFor(canRun: false, rules);

    private void ConvertFor(bool canRun, params EarlierRule[] rules)
    {
        var said = AccessConversion.Convert(new EarlierRules(rules, [new EarlierRun(_claude.Name!, Run: canRun)], []), _vault.Current.Sentences.Vaults[0], []).Access.Where(sentence => !sentence.IsDefault);
        _vault.Keep(_vault.Current.Sentences with { Access = [.. _vault.Current.Sentences.Access, .. said.Where(sentence => !_vault.Current.Sentences.Access.Any(one => one.Id == sentence.Id))] });
    }

    // Making and replacing secrets are left out: no row shows them, no agent can do either, and a request for one asks at most.
    private Dictionary<Probe, AccessRule> Decisions(Who? who = null) => (
        from at in Spots
        from action in new[] { AccessActions.Commands, AccessActions.Read }.Concat(AgentAccessPage.Changes)
        from kind in new[] { FieldType.Secret, FieldType.Text, FieldType.PrivateKey, FieldType.Passkey }
        select (Probe: new Probe(at.Name, action, kind), Request(who ?? _claude, at, action, new RuledType(kind)).Decide(_now).Answer))
        .ToDictionary(one => one.Probe, one => one.Answer);

    private AccessRequest Request(Who who, Spot at, AccessActions action, RuledType kind) => at.Key is { } key
        ? _vault.Current.Request(who, action, key.Item!, at.FieldName, kind)!
        : _vault.Current.RequestForNewItem(who, action, at.FieldName, kind, at.Project is { } project && ProjectTag.TryFor(project, at.Environment!, out var tag, out _) ? [tag] : [], []);

    private List<AccessRow> Rows(bool isAlone)
    {
        var page = Page(isAlone: isAlone);
        return [.. page.CanUse(), .. AgentAccessPage.Changes.Prepend(AccessActions.Read).SelectMany(page.Doing)];
    }

    private static int Strictness(AccessRule answer) => answer switch { AccessRule.Allow => 0, AccessRule.Ask => 1, _ => 2 };

    private static bool IsProduction(Spot at) => at.Environment == "production";

    private bool Names(AccessRow row, Probe probe)
    {
        var place = row.Place;
        var at = Spots.Single(spot => spot.Name == probe.At);
        return (row.Actions & probe.Action) != 0
            && (row.Kinds.Count == 0 || row.Kinds.Any(kind => kind.Type == probe.Kind && !kind.SetupKey))
            && (place.Item is null || string.Equals(place.Item, at.Key?.Item, StringComparison.OrdinalIgnoreCase))
            && (place.Field is null || place.Field.Name == at.FieldName)
            && (place.Fields is not { } group || PartsOf(at).Contains(SettingWords.Fields(group)))
            && ((place.Project is null && place.Names is null) || (at.Project is { } project && (place.Project == _vault.Place(project, "dev").ProjectId || place.Names?.Project == project)))
            && (place.Stage is null || (at is { Key: not null, Project: { } its } && place.Stage == _vault.Place(its, at.Environment!).EnvironmentId))
            && place.Stages switch { null => true, StageKind.None => at.Project is null, StageKind.Any => at.Project is not null, StageKind.Production => IsProduction(at), _ => at.Project is not null && !IsProduction(at) };
    }

    // The groups of fields keypaste 1.0.2 had a rule for that a probe's field is in.
    private string[] PartsOf(Spot at) => RequestSubject.OfField(at.FieldName).IsCustom
        ? at.Project is not null ? ["Project keys"] : at.Key == _card ? ["Custom fields", "Card fields"] : ["Custom fields"]
        : at.FieldName == "password" ? ["Passwords"] : [];

    private static int Rank(AccessPlace place) => place switch { { Field: not null } => 6, { Item: not null } => 5, { Stage: not null } => 4, { Project: not null } or { Names: not null } => 3, { Fields: not null } => 2, { Stages: not null } => 1, _ => 0 };

    // Whether a place lies within another. A project and a kind of environment don't hold each other, so the stricter of the two answers.
    // A group of fields holds only a field, and lies only in everything.
    private static bool IsInside(AccessPlace place, AccessPlace other) => Rank(other) switch
    {
        0 => Rank(place) > 0,
        2 => place.Field is not null,
        1 or 3 => Rank(place) >= 4,
        _ => Rank(place) > Rank(other),
    };

    // Nothing but a never covers private keys unnamed.
    private bool Covers(AccessRow row, Probe probe) =>
        Names(row, probe) && (row.Kinds.Count > 0 || row.Answer == AccessRule.Block || probe.Kind is not (FieldType.PrivateKey or FieldType.Passkey));

    // A row for something narrower: a place inside the other's, or a kind of value there. One nobody gave takes nothing from one that was.
    private static bool IsMoreExact(AccessRow row, AccessRow other)
    {
        var isPlace = IsInside(row.Place, other.Place);
        var isSame = Rank(row.Place) == Rank(other.Place) && row.Place.Fields == other.Place.Fields;
        var isKind = other.Kinds.Count == 0 && row.Kinds.Count > 0;
        return row.Key != other.Key && (row.IsOwn || !other.IsOwn) && (isPlace || isSame) && (other.Kinds.Count == 0 || row.Kinds.Count > 0)
            && (isPlace || isKind);
    }

    // Whether another row says what a probe gets: one for a narrower place or for the kind of value.
    private bool IsSaid(List<AccessRow> rows, AccessRow? row, Probe probe, AccessRule answer) => rows.Exists(other =>
        other.Key != row?.Key && Covers(other, probe) && (other.Answer == answer || Tells(other, probe)) && (row is null || IsMoreExact(other, row) || Rank(other.Place) > Rank(row.Place) || (row.Place.Fields is not null && (other.Place.Stages is not null || other.Place.Fields is not null))));

    // Whether what a row leaves out has something a probe is about in it.
    private bool Tells(AccessRow row, Probe probe)
    {
        var at = Spots.Single(spot => spot.Name == probe.At);
        string[] words =
        [
            new RuledType(probe.Kind).Shown,
            .. _vault.Current.Sentences.Access.All(sentence => sentence.Kind?.Type != probe.Kind) ? ["other kinds of value"] : (string[])[],
            .. at.Key?.Item == _login.Item ? ["Northwind"] : (string[])[],
            .. PartsOf(at) is { Length: > 0 } parts ? parts.Select(part => part.ToLowerInvariant()) : ["other fields"],
            .. at.Project is null ? ["what is in no project"] : new[] { at.Project, at.Environment!, IsProduction(at) ? "production" : "development" },
            .. at.Key is null || at.Project == "shopfront" ? ["added later", "other projects"] : (string[])[],
        ];
        return words.Any(word => row.Except.Contains(word, StringComparison.Ordinal));
    }

    // A row is untrue where the engine gives something it names another answer, and neither it nor a more exact row says so.
    private IEnumerable<string> Untrue(List<AccessRow> rows)
    {
        var decided = Decisions(_claude);
        return rows.Where(row => !row.FollowsUse).SelectMany(row => decided
            .Where(one => Covers(row, one.Key) && one.Value != row.Answer && !Tells(row, one.Key) && !IsSaid(rows, row, one.Key, one.Value))
            .Select(one => $"{Line(row)} {row.Except}, but {one.Key} gets {one.Value}"));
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
