using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Every row of an agent's page says what a request there gets, and a change of one does what it says and no more, over many settings.</summary>
[Trait("Level", "Integration")]
public sealed class AgentAccessTreeTests : IDisposable
{
    private static readonly Who _claude = Who.Agent("claude-code");
    private static readonly Who _codex = Who.Agent("codex");
    private static readonly DateTimeOffset _now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly AccessActions[] _actions = [AccessActions.Commands, AccessActions.Read, AccessActions.Save, AccessActions.Edit, AccessActions.DeleteForever];

    private readonly AccessVault _vault = new();
    private readonly VaultContents _contents;
    private readonly List<Value> _values = [];

    public AgentAccessTreeTests()
    {
        _vault.Key("shopfront", "dev", "STRIPE_KEY");
        _vault.Key("shopfront", "production", "STRIPE_KEY");
        _vault.Key("billing", "production", "DATABASE_URL");
        Add("Work", "Northwind", ItemKind.Login);
        Add("Work/Ops", "Router", ItemKind.Login, new FieldWrite("Private key", "made up", Protect: true, FieldType.PrivateKey));
        Add("", "Loose", ItemKind.None);
        Add("Work", "Runbook", ItemKind.SecureNote);
        Add("Money", "Visa", ItemKind.Card);
        Add("Money", "Mailgun", ItemKind.ApiKey);
        Add("Work", "Deploy", ItemKind.SshKey);
        _vault.Keep(_vault.Current.Sentences);
        _contents = VaultContents.Read(_vault.Vault);

        foreach (var item in _vault.Current.Items)
        {
            var at = _contents.Places.FirstOrDefault(place => _vault.Current.StagesOf(item.Id).Contains(place.Stage));
            _values.AddRange(new[] { RequestSubject.OfField("password") }.Concat(item.Subjects).Select(field => new Value(item, field, item.KindOf(field), at)));
        }
    }

    public void Dispose() => _vault.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_wide_yes_offers_to_replace_only_the_asks_it_still_reaches(bool forAll)
    {
        var who = forAll ? Who.AllAgents : _claude;
        var shop = _vault.Place("shopfront", "dev").ProjectId;
        var billing = _vault.Place("billing", "production").ProjectId;
        var all = Tree(Who.AllAgents);
        var tree = Tree(who);
        Ask(shop);
        Ask(billing);
        Replace();
        Assert.Equal((AccessRule.Allow, AccessRule.Allow), (Get(_claude, "STRIPE_KEY"), Get(_claude, "DATABASE_URL")));

        Ask(shop);
        _vault.Keep(Scope(who).Choose([shop])(_vault.Current));
        _vault.Keep(Scope(who).Choose([shop, billing])(_vault.Current));
        Assert.Equal(["shopfront, all environments"], Offered());
        Replace();
        Assert.Empty(Offered());
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Get(_claude, "STRIPE_KEY"), Get(_claude, "DATABASE_URL")));
        Assert.Equal(forAll ? AccessRule.Allow : AccessRule.Ask, Get(_codex, "STRIPE_KEY"));

        void Ask(string id) => _vault.Keep(all.Change(all.Top().Single(row => row.Place.Project == id), AccessRule.Ask).Write(_vault.Current));
        void Replace() => _vault.Keep(tree.Change(tree.Top()[0], AccessRule.Allow, replacing: AccessReplacing.Asks).Write(_vault.Current));
        IEnumerable<string> Offered() => tree.Change(tree.Top()[0], AccessRule.Allow).Asks.Select(left => Word.Join(left.Name));
    }

    [Fact]
    public void One_production_ask_cannot_be_set_aside_in_only_one_of_its_projects()
    {
        var tree = Tree(Who.AllAgents);
        var shop = _vault.Place("shopfront", "dev").ProjectId;
        var billing = _vault.Place("billing", "production").ProjectId;
        Allow(Who.AllAgents, AccessNodeKind.Everything);
        _vault.Keep(Scope(Who.AllAgents).Choose([shop])(_vault.Current));
        _vault.Keep(Scope(Who.AllAgents).Choose([shop, billing])(_vault.Current));
        _vault.Keep(tree.Change(Row(tree, AccessNodeKind.Production), AccessRule.Ask).Write(_vault.Current));

        var row = tree.Top()[0];
        Assert.Empty(tree.Change(row, AccessRule.Allow).Asks);
        _vault.Keep(tree.Change(row, AccessRule.Allow, replacing: AccessReplacing.Asks).Write(_vault.Current));
        Assert.Equal([AccessRule.Ask, AccessRule.Ask], new[] { "shopfront", "billing" }.Select(project =>
            _vault.Current.RequestForNewItem(_claude, AccessActions.Commands, "password", new RuledType(FieldType.Secret), [$"env:{project}:production"], []).Decide(_now).Answer));
    }

    [Fact]
    public void The_project_lists_an_agent_whose_scope_alone_changes_the_answer()
    {
        Allow(Who.AllAgents, AccessNodeKind.Everything);
        var shop = _vault.Place("shopfront", "dev").ProjectId;
        var billing = _vault.Place("billing", "production").ProjectId;
        _vault.Keep(Scope(_claude).Choose([shop])(_vault.Current));
        Assert.False(IsSeen(_claude, Of("DATABASE_URL")));
        Assert.Equal(AgentAnswer.Blocked, OwnAnswer());

        _vault.Keep(Scope(_claude).Choose([shop, billing])(_vault.Current));
        Assert.Equal(AccessRule.Ask, Get(_claude, "DATABASE_URL"));
        Assert.Equal(AgentAnswer.Asks, OwnAnswer());
        _vault.Keep(Scope(_claude).FollowAll()(_vault.Current));
        Assert.Equal([AgentAnswer.Allowed], Assert.Single(Read()).Answers);

        IReadOnlyList<AgentReading> Read() => AgentReading.Of(_vault.Current, "billing", ["production"], _now);
        AgentAnswer OwnAnswer() => Assert.Single(Assert.Single(Read(), row => row.Agent == _claude.Name).Answers);
    }

    [Fact]
    public void The_project_counts_keys_out_of_scope_even_when_another_key_is_picked()
    {
        var token = _vault.Key("billing", "production", "TOKEN");
        _vault.Keep(Scope(_claude).Choose([])(_vault.Current));
        _vault.Keep(Scope(_claude).Pick([], [Of("DATABASE_URL").Item.Id])(_vault.Current));
        Assert.True(IsSeen(_claude, Of("DATABASE_URL")));

        var rows = AgentReading.Of(_vault.Current, "billing", ["production"], _now);
        Assert.Equal([AgentAnswer.Asks], rows[0].Answers);
        Assert.Equal([AgentAnswer.SomeNever], Assert.Single(rows, row => row.Agent == _claude.Name).Answers);

        // The same summary for different keys still means the agent gets another answer.
        _vault.Keep(Scope(Who.AllAgents).Choose([])(_vault.Current));
        _vault.Keep(Scope(Who.AllAgents).Pick([], [token.Item!])(_vault.Current));
        rows = AgentReading.Of(_vault.Current, "billing", ["production"], _now);
        Assert.Equal([AgentAnswer.SomeNever, AgentAnswer.SomeNever], rows.Select(row => Assert.Single(row.Answers)));
    }

    [Fact]
    public void An_item_of_an_unknown_type_has_a_row_to_remove_its_setting()
    {
        MappedItem item = new("a1", new EntryName("", "Imported"), [], []) { IsKindUnknown = true };
        var map = AccessMaps.Of("vault", [], [item]);
        var place = new AccessPlace { Vault = "vault", Item = item.Id };
        var access = map.Follow(AccessMaps.Over([AccessMaps.Known("vault")], [new AccessSentence("ask", Who.AllAgents, AccessActions.Commands, place, null, AccessRule.Ask)]).Shown());
        AgentAccessTree tree = new(access, Who.AllAgents, VaultContents.None, _now);

        var own = Assert.Single(Every(tree, tree.Top()), row => row.Place.Item == item.Id);
        Assert.Equal(AccessRule.Ask, own.Said);
        Assert.DoesNotContain(tree.Clear(own)(access).Access, said => said.Id == "ask");
    }

    [Theory]
    [InlineData(false, AccessActions.Commands)]
    [InlineData(true, AccessActions.Commands)]
    [InlineData(true, AccessActions.Read)]
    [InlineData(true, AccessActions.Edit)]
    public void The_menu_names_an_explicit_ask_in_an_empty_place_for_its_action_alone(bool folder, AccessActions action)
    {
        var map = AccessMaps.Of("vault", [new("shop", "shop", [new("dev", "dev")], [])], [], "work");
        var place = folder ? new AccessPlace { Vault = "vault", Folder = "work", Outside = OutsideKind.Logins }
            : new AccessPlace { Vault = "vault", Stages = StageKind.Production };
        var contents = new VaultContents([], [new ContentFolder("work", "Work", [])], [], 0);
        var actions = action == AccessActions.Commands ? AccessActions.Use : action;
        var access = map.Follow(AccessMaps.Over([AccessMaps.Known("vault")], [new AccessSentence("ask", Who.AllAgents, actions, place, null, AccessRule.Ask)]).Shown());
        AgentAccessTree tree = new(access, Who.AllAgents, contents, _now);
        var row = action switch
        {
            AccessActions.Read => Row(tree, AccessNodeKind.ReadValues),
            AccessActions.Edit => tree.Under(Row(tree, AccessNodeKind.Changes)).Single(each => each.Actions == action),
            _ => folder ? tree.Top().Single(each => each.Outside == OutsideKind.Logins) : tree.Top()[0],
        };
        if (action != AccessActions.Commands)
        {
            Assert.Empty(tree.Change(tree.Top()[0], AccessRule.Allow).Asks);
        }

        var answer = tree.Change(row, AccessRule.Allow);
        var left = Assert.Single(answer.Asks);
        Assert.Contains(folder ? "work" : "Production", Word.Join(left.Name), StringComparison.Ordinal);
        Assert.Equal(AccessRule.Ask, Added(answer));
        Assert.Equal(AccessRule.Allow, Added(tree.Change(row, AccessRule.Allow, replacing: AccessReplacing.Asks)));

        AccessRule Added(AccessChange change) => map.Follow(change.Write(access)).RequestForNewItem(_claude, action, "password",
            new RuledType(FieldType.Secret), folder ? [] : ["env:shop:production"], folder ? ["work"] : []).Decide(_now).Answer;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_menu_for_chosen_projects_names_the_production_ask_before_the_first_production_key(bool onProject)
    {
        var map = AccessMaps.Of("vault", [new("shop", "shop", [new("dev", "dev")], [])], []);
        var ask = new AccessSentence("ask", Who.AllAgents, AccessActions.Use, new AccessPlace { Vault = "vault", Stages = StageKind.Production }, null, AccessRule.Ask);
        var yes = new AccessSentence("yes", Who.AllAgents, AccessActions.Commands, new AccessPlace { Vault = "vault", Project = "shop" }, null, AccessRule.Allow);
        var access = map.Follow(AccessMaps.Over([AccessMaps.Known("vault")], onProject ? [ask, yes] : [ask]));
        var chosen = map.Follow(new AgentScopePage(access, Who.AllAgents, VaultContents.None).Choose(["shop"])(access));
        AgentAccessTree tree = new(chosen, Who.AllAgents, VaultContents.None, _now);
        var project = Row(tree, AccessNodeKind.Project);
        Assert.Equal("dev", Assert.Single(tree.Under(project)).Place.Stage);
        var row = onProject ? project : tree.Top()[0];
        Assert.Contains(AccessRule.Ask, row.Answers);
        Assert.Single(tree.Change(row, AccessRule.Allow).Asks);
        Assert.DoesNotContain(tree.Top(), each => each.Kind == AccessNodeKind.Project && each.Place.Project != "shop");
        var changed = map.Follow(tree.Change(row, AccessRule.Allow, replacing: AccessReplacing.Asks).Write(chosen));
        Assert.Equal(AccessRule.Allow, changed.RequestForNewItem(_claude, AccessActions.Commands, "password", new RuledType(FieldType.Secret), ["env:shop:production"], []).Decide(_now).Answer);
    }

    [Fact]
    public void A_folder_that_goes_unasked_still_shows_its_empty_childs_ask()
    {
        var map = AccessMaps.Of("vault", [], [], "work", "ops");
        var contents = new VaultContents([], [new ContentFolder("work", "Work", []), new ContentFolder("ops", "Work/Ops", ["work"])], [], 0);
        var work = new AccessPlace { Vault = "vault", Folder = "work", Outside = OutsideKind.Logins };
        var access = map.Follow(AccessMaps.Over([AccessMaps.Known("vault")],
        [
            new AccessSentence("yes", Who.AllAgents, AccessActions.Commands, work, null, AccessRule.Allow),
            new AccessSentence("ask", Who.AllAgents, AccessActions.Use, work with { Folder = "ops" }, null, AccessRule.Ask),
        ]).Shown());
        AgentAccessTree tree = new(access, Who.AllAgents, contents, _now);
        var folder = Assert.Single(tree.Under(tree.Top().Single(row => row.Outside == OutsideKind.Logins)));
        Assert.Equal("ops", Assert.Single(tree.Under(folder)).Place.Folder);
        Assert.Contains(AccessRule.Ask, folder.Answers);
        Assert.Single(tree.Change(folder, AccessRule.Allow).Asks);
        var changed = map.Follow(tree.Change(folder, AccessRule.Allow, replacing: AccessReplacing.Asks).Write(access));
        Assert.Equal(AccessRule.Allow, changed.RequestForNewItem(_claude, AccessActions.Commands, "password", new RuledType(FieldType.Secret), [], ["ops", "work"]).Decide(_now).Answer);
    }

    [Fact]
    public void Choosing_an_end_for_commands_leaves_a_read_in_the_same_setting_alone()
    {
        Turn(Who.AllAgents, ScopeKind.ReadValues, true);
        AccessPlace here = new() { Vault = _vault.Current.Vault, InSight = true };
        _vault.Keep(_vault.Current.With(new AccessSentence("both", Who.AllAgents, AccessActions.Commands | AccessActions.Read, here, null, AccessRule.Allow)));
        var tree = Tree(Who.AllAgents);
        _vault.Keep(tree.Change(tree.Top()[0], AccessRule.Allow, AccessEnd.AtLock).Write(_vault.Current));
        _vault.Keep(_vault.Current.Sentences.SinceUnlock(new HashSet<string>()));

        Assert.Equal(AccessRule.Ask, Get(_claude, "STRIPE_KEY"));
        Assert.Equal(AccessRule.Allow, Decide(_claude, AccessActions.Read, Of("STRIPE_KEY")));
    }

    [Fact]
    public void The_row_for_all_changes_shows_its_end_until_the_parts_differ()
    {
        var tree = Tree(Who.AllAgents);
        _vault.Keep(tree.Change(Row(tree, AccessNodeKind.Changes), AccessRule.Allow, AccessEnd.AtLock).Write(_vault.Current));
        var changes = Row(tree, AccessNodeKind.Changes);
        Assert.Equal(AccessRule.Allow, changes.Said);
        Assert.Equal(AccessEnd.AtLock, changes.End);
        var saving = tree.Under(changes).Single(row => row.Actions == AccessActions.Save);
        _vault.Keep(tree.Change(saving, AccessRule.Allow).Write(_vault.Current));

        var mixed = Row(tree, AccessNodeKind.Changes);
        Assert.True(mixed.HasDifferentEnds);
        Assert.Null(mixed.End);
        _vault.Keep(tree.Change(mixed, AccessRule.Allow, AccessEnd.AtLock).Write(_vault.Current));
        Assert.All(tree.Under(Row(tree, AccessNodeKind.Changes)), row => Assert.Equal(AccessEnd.AtLock, row.End));
    }

    [Fact]
    public void Private_keys_and_passkeys_with_different_ends_do_not_claim_one()
    {
        Turn(Who.AllAgents, ScopeKind.Everything, true);
        AccessPlace here = new() { Vault = _vault.Current.Vault, InSight = true };
        _vault.Keep(_vault.Current.With(new AccessSentence("one", Who.AllAgents, AccessActions.Commands, here, new RuledType(FieldType.PrivateKey), AccessRule.Allow) { End = AccessEnd.AtLock }));
        _vault.Keep(_vault.Current.With(new AccessSentence("other", Who.AllAgents, AccessActions.Commands, here, new RuledType(FieldType.Passkey), AccessRule.Allow)));

        var keys = Row(Tree(Who.AllAgents), AccessNodeKind.PrivateKeys);
        Assert.Null(keys.End);
        Assert.True(keys.HasDifferentEnds);
    }

    [Fact]
    public void Replacing_agents_answers_leaves_one_said_again_after_the_menu_was_shown()
    {
        var place = new AccessPlace { Vault = _vault.Current.Vault, Stages = StageKind.Any };
        _vault.Keep(_vault.Current.With(new AccessSentence("one", _claude, AccessActions.Commands, place, null, AccessRule.Ask)));
        _vault.Keep(_vault.Current.With(new AccessSentence("other", _codex, AccessActions.Commands, place, null, AccessRule.Ask)));
        var tree = Tree(Who.AllAgents);
        var row = tree.Top()[0];
        Assert.Equal(2, tree.Change(row, AccessRule.Allow).Agents.Count);
        _vault.Keep(_vault.Current.With(new AccessSentence("later", _claude, AccessActions.Commands, place, null, AccessRule.Ask)));

        _vault.Keep(tree.Change(row, AccessRule.Allow, replacing: AccessReplacing.Agents).Write(_vault.Current));
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Get(_claude, "STRIPE_KEY"), Get(_codex, "STRIPE_KEY")));
    }

    /// <summary>One value in the vault, and the environment it is in.</summary>
    private sealed record Value(MappedItem Item, RequestSubject Field, RuledType Kind, AskedPlace? In)
    {
        internal OutsideKind? Outside => In is not null ? null : OutsideKinds.IsPrivateKey(Kind) ? OutsideKind.PrivateKeys : OutsideKinds.Of(Item.Kind);

        internal bool IsPrivateKey => OutsideKinds.IsPrivateKey(Kind);

        public override string ToString() => $"{Item.Name?.Title}.{Field.Name} in {In?.Project} {In?.Environment}";
    }

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    public void A_row_says_what_a_request_there_gets(int seed)
    {
#pragma warning disable CA5394 // The seed makes each run the same.
        Random random = new(seed);
        var mixed = 0;

        for (var round = 0; round < 60; round++)
        {
            Generate(random);

            foreach (var who in new[] { Who.AllAgents, _claude })
            {
                AgentAccessTree tree = new(_vault, who, _contents, _now);

                foreach (var row in Every(tree, tree.Top()))
                {
                    var action = (row.Actions & AccessActions.Use) != 0 ? AccessActions.Commands : row.Actions;
                    var its = _values.Where(value => IsSeen(who, value) && IsUnder(row, value)).ToList();

                    if (its.Count == 0 || row.Kind is AccessNodeKind.Changes or AccessNodeKind.Other || row.Kinds.Count > 0)
                    {
                        continue;
                    }

                    var given = its.Select(value => Decide(who, action, value)).Distinct().OrderBy(DecidedRule.Strictness).ToList();
                    mixed += given.Count > 1 ? 1 : 0;
                    Assert.True(given.SequenceEqual(row.Answers), $"{who.Name} {row.Key} says {string.Join(",", row.Answers)}, and gets {string.Join(",", given)}\n{Said()}");
                }
            }
        }

        Assert.True(mixed > 20, $"{mixed} mixed");
    }

    /// <summary>
    /// Whatever is said: every value of the row gets the answer but where the change named what stays, nothing outside it moves, a never set
    /// elsewhere is never lifted, and a change on one agent's page is for that agent alone.
    /// </summary>
    [Theory]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    public void A_change_gives_the_answer_to_its_row_and_names_what_it_leaves(int seed)
    {
        Random random = new(seed);
        var (left, replaced) = (0, 0);

        for (var round = 0; round < 60; round++)
        {
            Generate(random);

            // Changes before it, so it also meets what they set aside.
            for (var earlier = random.Next(4); earlier > 0; earlier--)
            {
                var (_, before) = Any(random);
                _vault.Keep(before.Tree.Change(before.Row, (AccessRule)random.Next(3), replacing: (AccessReplacing)random.Next(4)).Write(_vault.Current));
            }

            var (who, (tree, row)) = Any(random);
            var answer = (AccessRule)random.Next(3);
            var replacing = (AccessReplacing)random.Next(4);
            var end = answer == AccessRule.Allow && random.Next(2) == 0 ? AccessEnd.At(_now.AddHours(1)) : null;
            var (mine, other) = (Decisions(who), Decisions(_codex));
            var said = Said();
            var nevers = _values.SelectMany(value => _actions.Select(action => (value, action))).Where(each => IsNarrowerNever(row, each.value, Request(who, each.action, each.value).Decide(_now).By)).ToHashSet();

            var change = tree.Change(row, answer, end, replacing);
            _vault.Keep(change.Write(_vault.Current));

            var what = $"{who.Name} {row.Key} to {answer} replacing {replacing}\n{said}\nnow\n{Said()}";
            var after = Decisions(who);
            left += change.Asks.Count + change.Nevers.Count;
            replaced += replacing.HasFlag(AccessReplacing.Asks) ? 1 : 0;
            Assert.True(!replacing.HasFlag(AccessReplacing.Asks) || change.Asks.Count == 0 || answer == AccessRule.Ask, $"still asks: {what}");

            foreach (var ((value, action), now) in after)
            {
                var was = mine[(value, action)];

                if (IsIts(row, value, action) && IsSeen(who, value))
                {
                    var isNamed = (now == AccessRule.Ask ? change.Asks : now == AccessRule.Block ? change.Nevers : change.Allows).Count > 0;
                    Assert.True(now == answer || isNamed, $"{value} gets {now} unnamed: {what}");
                    Assert.True(now == AccessRule.Block || !nevers.Contains((value, action)), $"{value} lost its never: {what}");
                }
                else if (!IsIts(row, value, action) && !value.IsPrivateKey && !(answer == AccessRule.Allow && value.Kind.NamedOnly))
                {
                    Assert.True(now == was, $"{value} {action} moved from {was} to {now}: {what}");
                }
            }

            if (who == _claude)
            {
                Assert.Equal(other, Decisions(_codex));
            }
        }

        Assert.True(left > 0 && replaced > 10, $"{left} left, {replaced} replaced");

        // A never for a part of the row, which only its own row changes.
        bool IsNarrowerNever(AccessNode row, Value value, string? by) => _vault.Current.Sentence(by) is AccessSentence { IsDefault: false, Answer: AccessRule.Block } never && IsUnder(row, value)
            && _values.Where(each => Covers(never.Place, each)).ToList() is var its && its.TrueForAll(each => each.Kind.NamedOnly || IsUnder(row, each)) && _values.Any(each => IsUnder(row, each) && !its.Contains(each));
    }

    /// <summary>What was turned off asks once it is turned on again, and what goes unasked is only ever what was on when that was said.</summary>
    [Fact]
    public void A_kind_turned_off_and_on_again_asks()
    {
        Turn(Who.AllAgents, ScopeKind.Logins, isOn: true);
        Turn(Who.AllAgents, ScopeKind.Cards, isOn: true);
        Allow(Who.AllAgents, AccessNodeKind.Everything);
        Assert.Equal((AccessRule.Allow, AccessRule.Allow, AccessRule.Allow), (Get(_claude, "Northwind"), Get(_claude, "Visa"), Get(_claude, "DATABASE_URL")));

        Turn(Who.AllAgents, ScopeKind.Logins, isOn: false);
        Turn(Who.AllAgents, ScopeKind.Logins, isOn: true);
        Turn(Who.AllAgents, ScopeKind.Notes, isOn: true);

        Assert.Equal((AccessRule.Ask, AccessRule.Ask, AccessRule.Allow, AccessRule.Allow), (Get(_claude, "Northwind"), Get(_claude, "Runbook"), Get(_claude, "Visa"), Get(_claude, "DATABASE_URL")));
    }

    /// <summary>With all projects one added later goes unasked; with chosen ones, only those ticked when it was said.</summary>
    [Fact]
    public void A_project_ticked_later_asks()
    {
        Allow(Who.AllAgents, AccessNodeKind.Projects);
        Assert.Equal(AccessRule.Allow, New("added-later"));
        var shopfront = _vault.Place("shopfront", "dev").ProjectId;
        var billing = _vault.Place("billing", "production").ProjectId;

        _vault.Keep(Scope(Who.AllAgents).Choose([shopfront])(_vault.Current));
        _vault.Keep(Scope(Who.AllAgents).Choose([shopfront, billing])(_vault.Current));

        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Get(_claude, "STRIPE_KEY"), Get(_claude, "DATABASE_URL")));
        _vault.Keep(Scope(Who.AllAgents).Choose(null)(_vault.Current));
        Assert.Equal((AccessRule.Allow, AccessRule.Ask, AccessRule.Ask), (Get(_claude, "STRIPE_KEY"), Get(_claude, "DATABASE_URL"), New("added-later")));

        AccessRule New(string project) => _vault.Current.RequestForNewItem(_claude, AccessActions.Commands, "password", new RuledType(FieldType.Secret), [$"env:{project}"], []).Decide(_now).Answer;
    }

    /// <summary>All agents' wide yes reaches a login only for an agent that follows their scope, and again once it does again.</summary>
    [Fact]
    public void All_agents_yes_reaches_no_login_of_an_agent_with_a_scope_of_its_own()
    {
        Turn(Who.AllAgents, ScopeKind.Everything, isOn: true);
        Allow(Who.AllAgents, AccessNodeKind.Everything);
        Assert.False(Scope(_claude).IsOwn);

        Turn(_claude, ScopeKind.Notes, isOn: false);

        Assert.True(Scope(_claude).IsOwn);
        Assert.Equal((AccessRule.Ask, AccessRule.Allow, AccessRule.Allow), (Get(_claude, "Northwind"), Get(_claude, "STRIPE_KEY"), Get(_codex, "Northwind")));
        _vault.Keep(Scope(_claude).FollowAll()(_vault.Current));
        Assert.Equal((false, AccessRule.Allow), (Scope(_claude).IsOwn, Get(_claude, "Northwind")));
    }

    /// <summary>A tool whose commands were off in 1.0.2 is hidden everything by one Never on Everything, which its page shows as its own and one press takes back.</summary>
    [Fact]
    public void Commands_off_in_102_are_a_never_on_the_everything_row_that_one_press_takes_back()
    {
        _vault.Keep(_vault.Current.Sentences with { Access = [.. _vault.Current.Sentences.Access, new AccessSentence("run-off", _claude, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Block)] });
        AgentAccessTree tree = new(_vault, _claude, _contents, _now);
        var row = tree.Top()[0];

        Assert.Equal((AccessNodeKind.Everything, AccessRule.Block, AccessRule.Block, AccessSource.Own, 1), (row.Kind, row.Answer, row.Said, row.Source, tree.OwnCount));
        _vault.Keep(tree.Change(row, AccessRule.Ask).Write(_vault.Current));
        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (Get(_claude, "STRIPE_KEY"), new AgentAccessTree(_vault, _claude, _contents, _now).Top()[0].Answer));
        Assert.DoesNotContain(_vault.Current.Sentences.Access, said => said is { IsDefault: false, Answer: AccessRule.Block });
    }

    /// <summary>Production goes unasked in place of a project's ask. The project set to Never then leaves nothing unasked there, and set to Ask it asks.</summary>
    [Fact]
    public void What_an_answer_sets_aside_is_no_answer_of_its_own()
    {
        Set(AccessNodeKind.Project, AccessRule.Ask);
        Set(AccessNodeKind.Production, AccessRule.Allow, AccessReplacing.Asks);
        var held = _vault.Current.Sentences;
        Assert.Equal(2, held.Access.Count(said => !said.IsDefault));

        Assert.Empty(Change(AccessNodeKind.Project, AccessRule.Block, AccessReplacing.None).Allows);
        Set(AccessNodeKind.Project, AccessRule.Ask);
        Assert.Equal(AccessRule.Ask, Live());
        _vault.Keep(held);
        Assert.Equal(AccessRule.Allow, Live());

        AccessRule Live() => _vault.Current.RequestForNewItem(_claude, AccessActions.Commands, "password", new RuledType(FieldType.Secret), ["env:shopfront:production"], []).Decide(_now).Answer;

        AccessChange Change(AccessNodeKind kind, AccessRule answer, AccessReplacing replacing)
        {
            AgentAccessTree tree = new(_vault, Who.AllAgents, _contents, _now);
            return tree.Change(tree.Top().First(row => row.Kind == kind && (kind != AccessNodeKind.Project || row.Place.Names?.Project == "shopfront")), answer, replacing: replacing);
        }

        void Set(AccessNodeKind kind, AccessRule answer, AccessReplacing replacing = AccessReplacing.None) => _vault.Keep(Change(kind, answer, replacing).Write(_vault.Current));
    }

    /// <summary>Reading values set for one agent leaves what it finds, and what all agents may do, as they were, and goes back alone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reading_values_set_for_one_agent_gives_it_no_scope_of_its_own(bool isOn)
    {
        Turn(Who.AllAgents, ScopeKind.Everything, isOn: true);
        Turn(Who.AllAgents, ScopeKind.ReadValues, isOn: !isOn);
        Allow(Who.AllAgents, AccessNodeKind.Everything);

        Turn(_claude, ScopeKind.ReadValues, isOn);
        Assert.Equal((false, true, isOn, !isOn), (Scope(_claude).IsOwn, Scope(_claude).IsReadingOwn, _vault.Current.Reads(_claude).IsOn, _vault.Current.Reads(_codex).IsOn));
        Assert.Equal((AccessRule.Allow, AccessRule.Allow), (Get(_claude, "Northwind"), Get(_claude, "STRIPE_KEY")));

        // A scope of its own set, and dropped, leaves reading as it was too.
        Turn(_claude, ScopeKind.Notes, isOn: false);
        Assert.Equal((true, isOn), (Scope(_claude).IsOwn, _vault.Current.Reads(_claude).IsOn));
        _vault.Keep(Scope(_claude).FollowAll()(_vault.Current));
        Assert.Equal((false, true, isOn), (Scope(_claude).IsOwn, Scope(_claude).IsReadingOwn, _vault.Current.Reads(_claude).IsOn));

        _vault.Keep(Scope(_claude).FollowAllReading()(_vault.Current));
        Assert.Equal((false, !isOn), (Scope(_claude).IsReadingOwn, _vault.Current.Reads(_claude).IsOn));
    }

    /// <summary>Everything goes unasked for one agent, and the ask all agents have for production holds until it is replaced, for that agent alone.</summary>
    [Fact]
    public void An_ask_all_agents_have_holds_until_it_is_replaced_for_one()
    {
        AgentAccessTree all = Tree(Who.AllAgents);
        _vault.Keep(all.Change(Row(all, AccessNodeKind.Production), AccessRule.Ask).Write(_vault.Current));
        AgentAccessTree mine = Tree(_claude);
        var change = mine.Change(Row(mine, AccessNodeKind.Everything), AccessRule.Allow);
        _vault.Keep(change.Write(_vault.Current));

        Assert.Equal([("Production keys, all projects", true)], change.Asks.Select(left => (Word.Join(left.Name), left.IsOfAllAgents)));
        Assert.Equal(AccessRule.Ask, Get(_claude, "DATABASE_URL"));

        _vault.Keep(mine.Change(Row(mine, AccessNodeKind.Everything), AccessRule.Allow, null, AccessReplacing.Asks).Write(_vault.Current));
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Get(_claude, "DATABASE_URL"), Get(_codex, "DATABASE_URL")));
    }

    /// <summary>A yes with an end takes the place of a lasting one, so nothing goes unasked past it, and what was asked under it asks again then.</summary>
    [Fact]
    public void A_yes_with_an_end_leaves_nothing_unasked_after_it()
    {
        AgentAccessTree tree = Tree(_claude);
        var project = Row(tree, AccessNodeKind.Projects);
        _vault.Keep(tree.Change(project, AccessRule.Allow).Write(_vault.Current));
        _vault.Keep(tree.Change(Row(tree, AccessNodeKind.Production), AccessRule.Ask).Write(_vault.Current));

        _vault.Keep(tree.Change(project, AccessRule.Allow, AccessEnd.At(_now.AddHours(1)), AccessReplacing.Asks).Write(_vault.Current));

        Assert.Equal((AccessRule.Allow, AccessRule.Allow), (Get(_claude, "STRIPE_KEY"), Get(_claude, "DATABASE_URL")));
        Assert.All(_values.Where(value => value.In is not null), value => Assert.Equal(AccessRule.Ask, Request(_claude, AccessActions.Commands, value).Decide(_now.AddHours(1)).Answer));
        Assert.Contains(_vault.Current.Sentences.Access, sentence => sentence is { IsDefault: false, Answer: AccessRule.Ask, Place.Stages: StageKind.Production });
    }

    /// <summary>No wide yes gives a private key, a value into the conversation or a change, and a wide never takes them all.</summary>
    [Fact]
    public void A_wide_yes_gives_only_what_it_names()
    {
        Turn(Who.AllAgents, ScopeKind.Everything, isOn: true);
        Turn(Who.AllAgents, ScopeKind.ReadValues, isOn: true);
        Allow(_claude, AccessNodeKind.Everything);
        var key = _values.Single(value => value.IsPrivateKey);
        var login = _values.First(value => value.Item.Name!.Title == "Northwind");

        Assert.Equal((AccessRule.Ask, AccessRule.Block), (Decide(_claude, AccessActions.Commands, key), Decide(_claude, AccessActions.Read, key)));
        Assert.All(new[] { AccessActions.Read, AccessActions.WebRequests, AccessActions.Save, AccessActions.Edit, AccessActions.DeleteForever }, action => Assert.Equal(AccessRule.Ask, Decide(_claude, action, login)));

        AgentAccessTree tree = Tree(_claude);
        _vault.Keep(tree.Change(Row(tree, AccessNodeKind.Everything), AccessRule.Block).Write(_vault.Current));
        Assert.All(new[] { key, login }, value => Assert.Equal(AccessRule.Block, Decide(_claude, AccessActions.Commands, value)));
        Allow(_claude, AccessNodeKind.PrivateKeys);
        Assert.Equal(AccessRule.Block, Decide(_claude, AccessActions.Commands, login));
    }

    /// <summary>The switches say what is on, what each has and how much of everything that is.</summary>
    [Fact]
    public void The_switches_start_with_projects_and_say_what_is_on()
    {
        Assert.Equal(
            [(ScopeKind.Everything, SwitchState.Partly), (ScopeKind.Projects, SwitchState.On), (ScopeKind.Logins, SwitchState.Off), (ScopeKind.Notes, SwitchState.Off), (ScopeKind.Cards, SwitchState.Off), (ScopeKind.Others, SwitchState.Off), (ScopeKind.PrivateKeys, SwitchState.Off), (ScopeKind.ReadValues, SwitchState.On)],
            Scope(Who.AllAgents).Switches.Select(row => (row.Kind, row.State)));

        Turn(Who.AllAgents, ScopeKind.ReadValues, isOn: false);
        Turn(Who.AllAgents, ScopeKind.Everything, isOn: true);
        var switches = Scope(Who.AllAgents).Switches;
        Assert.All(switches.SkipLast(1), row => Assert.Equal(SwitchState.On, row.State));
        Assert.Equal((SwitchState.Off, 3, 2), (switches[^1].State, switches.Single(row => row.Kind == ScopeKind.Logins).On, switches.Single(row => row.Kind == ScopeKind.PrivateKeys).Of));

        var folder = _contents.Folders.Single(held => held.Name == "Money").Id;
        _vault.Keep(Scope(Who.AllAgents).Pick([folder], [])(_vault.Current));
        Turn(Who.AllAgents, ScopeKind.Everything, isOn: false);
        Assert.Equal(["Money"], Scope(Who.AllAgents).Picks.Select(pick => pick.Name));
        Assert.Equal((true, false, false), (IsSeen(_claude, Of("Visa")), IsSeen(_claude, Of("Northwind")), IsSeen(_claude, Of("STRIPE_KEY"))));
        _vault.Keep(Scope(Who.AllAgents).Remove(Scope(Who.AllAgents).Picks[0])(_vault.Current));
        Assert.False(IsSeen(_claude, Of("Visa")));
    }

    /// <summary>A folder the person picked shows no private key, which its own switch or its own pick does.</summary>
    [Fact]
    public void A_picked_folder_shows_no_private_key_and_a_picked_item_is_whole()
    {
        var key = _values.Single(value => value.IsPrivateKey);
        var folder = _contents.Folders.Single(held => held.Name == "Work").Id;
        _vault.Keep(Scope(_claude).Pick([folder], [])(_vault.Current));
        Assert.Equal((true, false), (IsSeen(_claude, Of("Router")), IsSeen(_claude, key)));
        _vault.Keep(Scope(_claude).Pick([], [key.Item.Id])(_vault.Current));
        Assert.True(IsSeen(_claude, key));
        Assert.False(IsSeen(_codex, Of("Router")));
    }

    private AgentScopePage Scope(Who who) => new(_vault, who, _contents);

    private AgentAccessTree Tree(Who who) => new(_vault, who, _contents, _now);

    private static AccessNode Row(AgentAccessTree tree, AccessNodeKind kind) => tree.Top().First(row => row.Kind == kind);

    private void Turn(Who who, ScopeKind kind, bool isOn) => _vault.Keep(Scope(who).Turn(kind, isOn)(_vault.Current));

    private void Allow(Who who, AccessNodeKind kind) => _vault.Keep(Tree(who).Change(Row(Tree(who), kind), AccessRule.Allow).Write(_vault.Current));

    private Value Of(string title) => _values.First(value => value.Item.Name!.Title == title);

    private AccessRule Get(Who who, string title) => Decide(who, AccessActions.Commands, Of(title));

    private (Who Who, (AgentAccessTree Tree, AccessNode Row)) Any(Random random)
    {
        var who = random.Next(2) == 0 ? Who.AllAgents : _claude;
        AgentAccessTree tree = new(_vault, who, _contents, _now);
        var rows = Every(tree, tree.Top()).Where(row => row.Kind is not (AccessNodeKind.Changes or AccessNodeKind.Other) && row.Kinds.Count == 0).ToList();
        return (who, (tree, rows[random.Next(rows.Count)]));
    }

    private void Add(string folder, string title, ItemKind kind, params FieldWrite[] fields)
    {
        _vault.Vault.AddEntry(new VaultEntry { GroupPath = folder, Title = title, Password = "made up" });
        Assert.Equal(fields.Length > 0, fields.Length > 0 && _vault.Vault.SetFields(new EntryName(folder, title), fields));

        if (kind != ItemKind.None)
        {
            _vault.Vault.SetKind(new EntryName(folder, title), kind);
        }
    }

    private static IEnumerable<AccessNode> Every(AgentAccessTree tree, IEnumerable<AccessNode> rows) => rows.SelectMany(row => row.HasParts ? Every(tree, tree.Under(row)).Prepend(row) : [row]);

    private AccessRequest Request(Who who, AccessActions action, Value value) => _vault.Current.Request(who, action, value.Item.Id, value.Field, value.Kind, value.In?.Stage)!;

    // As an agent's request is decided once it is known to be the person's tool, apart from what hides it.
    private AccessRule Decide(Who who, AccessActions action, Value value) => Request(who, action, value).Decide(_now).Answer;

    private bool IsSeen(Who who, Value value) => Request(who, AccessActions.Commands, value).Sees(_now).Sight == Sight.Shown;

    private Dictionary<(Value Value, AccessActions Action), AccessRule> Decisions(Who who) =>
        _values.SelectMany(value => _actions.Select(action => (value, action))).ToDictionary(each => each, each => Decide(who, each.action, each.value));

    private static bool IsIts(AccessNode row, Value value, AccessActions action) => (row.Actions & action) != 0 && IsUnder(row, value);

    private static bool IsUnder(AccessNode row, Value value) => !value.Kind.NamedOnly && row.Kind switch
    {
        AccessNodeKind.Projects => value.In is not null,
        AccessNodeKind.Production => value.In?.Environment == "production",
        AccessNodeKind.Project => value.In?.ProjectId == row.Place.Project,
        AccessNodeKind.Environment => value.In?.EnvironmentId == row.Place.Stage,
        AccessNodeKind.Outside => value.Outside == row.Outside,
        AccessNodeKind.Folder => value.Outside == row.Outside && value.Item.Folders.Contains(row.Place.Folder!),
        AccessNodeKind.Item => value.Item.Id == row.Place.Item,
        AccessNodeKind.Field => value.Item.Id == row.Place.Item && value.Field == row.Place.Field,
        _ => true,
    };

    private static bool Covers(AccessPlace place, Value value) =>
        (place.Item is null || place.Item == value.Item.Id) && (place.Field is null || place.Field == value.Field) && (place.Folder is null || value.Item.Folders.Contains(place.Folder))
        && (place.Project is null || place.Project == value.In?.ProjectId) && (place.Stage is null || place.Stage == value.In?.EnvironmentId) && (place.Outside is null || place.Outside == value.Outside)
        && place.Stages switch { null => true, StageKind.Any => value.In is not null, StageKind.Production => value.In?.Environment == "production", _ => value.In is null };

    private string Said() => string.Join('\n', _vault.Current.Sentences.Access.Where(sentence => !sentence.IsDefault).Select(sentence => $"{sentence.Who.Name ?? "all"} {sentence.Answer} {sentence.Actions} {sentence.Place with { Vault = null }} kept {sentence.Kept?.Places.Count} {string.Join(",", sentence.Kept?.Kinds ?? [])} {sentence.Kept?.HasPrivateKeys}"));

    // Scopes and answers as the person could have set them: each change is made as the pages make it.
    private void Generate(Random random)
    {
        _vault.Keep(AccessSentences.Defaults.Reading());

        for (var step = random.Next(3, 9); step > 0; step--)
        {
            var who = random.Next(2) == 0 ? Who.AllAgents : random.Next(3) == 0 ? _codex : _claude;

            if (random.Next(3) == 0)
            {
                var kind = (ScopeKind)random.Next(8);
                Turn(who, kind, random.Next(3) != 0);
            }
            else
            {
                var tree = Tree(who);
                var rows = Every(tree, tree.Top()).Where(row => row.Kind != AccessNodeKind.Other).ToList();
                _vault.Keep(tree.Change(rows[random.Next(rows.Count)], (AccessRule)random.Next(3)).Write(_vault.Current));
            }

            if (random.Next(6) == 0)
            {
                var item = _values[random.Next(_values.Count)].Item.Id;
                _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), who, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Item = item }, null, (AccessRule)random.Next(3))));
            }
        }
    }
#pragma warning restore CA5394
}
