using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What an agent about to be connected would get beyond a new one is said whole, and asking each time leaves it none of it, now or later.</summary>
[Trait("Level", "Integration")]
public sealed class ConnectingAccessTests : IDisposable
{
    private static readonly Who _claude = Who.Agent("claude-code");
    private static readonly Who _cursor = Who.Agent("cursor");
    private static readonly RuledType _privateKey = new(FieldType.PrivateKey);
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 14, 20, 0, TimeSpan.Zero);

    private readonly AccessVault _vault = new();
    private readonly AskedKey _database;
    private readonly AskedKey _login;

    public ConnectingAccessTests()
    {
        _vault.Keep(AccessSentences.Defaults);
        _database = _vault.Key("keypaste-services", "dev", "DATABASE_URL");
        _vault.Key("keypaste-services", "production", "DATABASE_URL");
        _vault.Key("shopfront", "dev", "PORT");
        _login = _vault.Login("Work", "Northwind");
    }

    public void Dispose() => _vault.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_choice_on_reconnecting_starts_from_the_shared_switches(bool asks)
    {
        Turn(ScopeKind.ReadValues);
        Turn(ScopeKind.Logins);
        Say(Who.AllAgents, AccessActions.Read | AccessActions.Commands, AccessRule.Allow);
        AgentScopePage own = new(_vault, _cursor, Contents);
        _vault.Keep(own.Choose([_vault.Place("shopfront", "dev").ProjectId])(_vault.Current));
        _vault.Keep(own.Turn(ScopeKind.ReadValues, false)(_vault.Current));
        var database = Vault with { Item = _database.Item };
        var login = Vault with { Item = _login.Item };
        Say(_cursor, AccessActions.Commands, AccessRule.Ask, database);
        Say(_cursor, AccessActions.Commands, AccessRule.Block, login);
        var rules = AgentRules.Defaults.Connecting(_claude.Name!).Connecting(_cursor.Name!) with { Sentences = _vault.Current.Sentences };
        var disconnected = rules.Disconnecting(_cursor.Name!);
        _vault.Keep(disconnected.Sentences);

        var choice = Connecting();
        Assert.Contains(choice.Switches, row => row.Kind == ScopeKind.ReadValues);
        var chosen = disconnected with { Sentences = asks ? choice.AskEachTime() : _vault.Current.Sentences };
        _vault.Keep(chosen.ConnectingTool(_cursor.Name!, "maker").Sentences);

        Assert.True(Sees(_cursor, _database));
        Assert.True(SeenChoice.Of(_vault.Current, _cursor).AllProjects);
        Assert.Equal((asks, asks, !asks), (own.IsOwn, own.IsReadingOwn, _vault.Current.Reads(_cursor).IsOn));
        Assert.Equal(AccessRule.Ask, Answer(_cursor, AskedFor.Command, _database));
        Assert.Equal(AccessRule.Block, Answer(_cursor, AskedFor.Command, _login));
        Assert.Equal(asks ? AccessRule.Block : AccessRule.Allow, Answer(_cursor, AskedFor.Read, _database));
        Assert.Contains(_vault.Current.Sentences.Access, said => said.Who == _cursor && said.Place == database && said.Answer == AccessRule.Ask);
        Assert.Contains(_vault.Current.Sentences.Access, said => said.Who == _cursor && said.Place == login && said.Answer == AccessRule.Block);
        Assert.True(_vault.Current.Reads(_claude).IsOn);
    }

    [Fact]
    public void Disconnecting_the_last_tool_leaves_no_empty_scope_and_keeps_what_was_hidden()
    {
        _vault.Keep(new AgentScopePage(_vault, Who.AllAgents, Contents).Choose([_vault.Place("shopfront", "dev").ProjectId])(_vault.Current));
        _vault.Keep(_vault.Current.With(new SightSentence("hidden", _cursor, Vault with { Item = _database.Item }, Sight.Never)));
        var rules = AgentRules.Defaults.Connecting(_cursor.Name!) with { Sentences = _vault.Current.Sentences };
        _vault.Keep(rules.Disconnecting(_cursor.Name!).Sentences);

        Assert.True(SeenChoice.Of(_vault.Current, _cursor).AllProjects);
        Assert.False(Sees(_cursor, _database));
        Assert.True(Sees(_claude, _database));
    }

    [Fact]
    public void Connecting_names_the_projects_when_their_yeses_end_differently()
    {
        var first = _vault.Place("keypaste-services", "dev");
        var second = _vault.Place("shopfront", "dev");
        var later = AccessEnd.At(_now.AddHours(4));
        Say(Who.AllAgents, AccessActions.Commands, AccessRule.Allow, Vault with { Project = first.ProjectId }, end: AccessEnd.AtLock);
        Say(Who.AllAgents, AccessActions.Commands, AccessRule.Allow, Vault with { Project = second.ProjectId }, end: later);

        Assert.Equal([(first.Project, AccessEnd.AtLock), (second.Project, later)], Connecting().Rows.Select(row => (row.Place.Names?.Project, row.End)));
    }

    [Fact]
    public void Connecting_names_both_the_wider_read_and_its_exception_when_their_ends_differ()
    {
        Turn(ScopeKind.ReadValues);
        var project = _vault.Place("shopfront", "dev").ProjectId;
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow);
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow, Vault with { Project = project }, end: AccessEnd.AtLock);

        var rows = Connecting().Rows;
        Assert.All(rows, row => Assert.False(row.HasDifferentEnds));
        Assert.Contains(rows, row => row.Place.Project is null && row.Actions == AccessActions.Read && row.End is null);
        Assert.Contains(rows, row => row.Place.Project == project && row.Actions == AccessActions.Read && row.End == AccessEnd.AtLock);
    }

    [Fact]
    public void Reading_private_keys_keeps_its_end_alongside_a_wider_read()
    {
        Turn(ScopeKind.ReadValues);
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow, end: AccessEnd.AtLock);
        var later = AccessEnd.At(_now.AddHours(2));
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow, kind: _privateKey, end: later);

        var rows = Connecting().Rows;
        Assert.Contains(rows, row => row.Actions == AccessActions.Read && row.Kinds.Count == 0 && row.End == AccessEnd.AtLock);
        Assert.Contains(rows, row => row.Actions == AccessActions.Read && row.Kinds is [var one] && one == _privateKey && row.End == later);
    }

    [Fact]
    public void Connecting_keeps_the_ends_of_private_keys_and_passkeys_apart()
    {
        var passkey = new RuledType(FieldType.Passkey);
        Say(Who.AllAgents, AccessActions.Commands, AccessRule.Allow, kind: _privateKey, end: AccessEnd.AtLock);
        Say(Who.AllAgents, AccessActions.Commands, AccessRule.Allow, kind: passkey);

        var rows = Connecting().Rows;
        Assert.All(rows, row => Assert.False(row.HasDifferentEnds));
        Assert.Contains(rows, row => row.Kinds is [var one] && one == _privateKey && row.End == AccessEnd.AtLock);
        Assert.Contains(rows, row => row.Kinds is [var one] && one == passkey && row.End is null);
    }

    [Fact]
    public void Asking_each_time_stays_at_a_new_agents_scope_and_limit()
    {
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Allow);
        _vault.Keep(Connecting().AskEachTime());
        Turn(ScopeKind.Logins);
        Turn(ScopeKind.ReadValues);
        Say(Who.AllAgents, AccessActions.Read | AccessActions.Use, AccessRule.Allow);
        _vault.Keep(new AgentAccessTree(_vault, Who.AllAgents, Contents, _now).AskTogether(SetRequestRules.DefaultFields + 1)(_vault.Current));

        AgentScopePage page = new(_vault, _cursor, Contents);
        Assert.Equal(SwitchState.Off, page.Switches.Single(row => row.Kind == ScopeKind.Logins).State);
        Assert.False(_vault.Current.Reads(_cursor).IsOn);
        Assert.Equal(SetRequestRules.DefaultFields, _vault.Current.Sentences.MostTogether(_cursor));
        Assert.False(Connecting().IsMore);
        Assert.Equal(AccessRule.Block, Answer(_cursor, AskedFor.Read, _database));
        Assert.Equal(AccessRule.Ask, Answer(_cursor, AskedFor.Command, _database));

        _vault.Keep(page.Turn(ScopeKind.ReadValues, true)(_vault.Current));
        Assert.Equal(AccessRule.Ask, Answer(_cursor, AskedFor.Read, _database));
    }

    [Fact]
    public void Connecting_visits_a_mixed_branch_once_at_each_level()
    {
        const string folder = "Home/One/Two/Three/Four/Five/Six/Seven";
        var first = _vault.Login(folder, "First");
        _vault.Login(folder, "Second");
        Turn(ScopeKind.Logins);
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Allow, Vault with { Item = first.Item });
        var contents = Contents;
        var folders = new Counted<ContentFolder>(contents.Folders);
        var items = new Counted<ContentItem>(contents.Items);

        ConnectingAccess connection = new(_vault.Current, _cursor, contents with { Folders = folders, Items = items }, _now);

        Assert.Equal(first.Item, Assert.Single(connection.Rows).Place.Item, ignoreCase: true);
        Assert.InRange(folders.Reads, 0, folders.Count * 2);
        Assert.InRange(items.Reads, 0, items.Count * 2);
    }

    [Fact]
    public void Connecting_names_picked_folders_and_items_in_one_pass()
    {
        foreach (var index in Enumerable.Range(1, 18))
        {
            _vault.Login($"Work/{index}", $"Login {index}");
        }

        var contents = Contents;
        AgentScopePage scope = new(_vault, Who.AllAgents, contents);
        _vault.Keep(scope.Pick([.. contents.Folders.Select(folder => folder.Id)], [.. contents.Items.Select(item => item.Id)])(_vault.Current));
        var folders = new Counted<ContentFolder>(contents.Folders);
        var items = new Counted<ContentItem>(contents.Items);

        ConnectingAccess connection = new(_vault.Current, _cursor, contents with { Folders = folders, Items = items }, _now);

        Assert.All(connection.Picks, pick => Assert.NotNull(pick.Name));
        Assert.Equal(folders.Count, connection.Picks.Count(pick => pick.IsFolder));
        Assert.InRange(folders.Reads, 0, folders.Count * 2);
        Assert.InRange(items.Reads, 0, items.Count * 2);
    }

    [Fact]
    public void Connecting_looks_up_what_each_item_was_given_without_rereading_every_answer()
    {
        Turn(ScopeKind.Logins);
        foreach (var index in Enumerable.Range(1, 24))
        {
            var item = _vault.Login("Work", $"Login {index}");
            Say(Who.AllAgents, AccessActions.Use, index % 2 == 0 ? AccessRule.Allow : AccessRule.Ask, Vault with { Item = item.Item });
        }

        var said = _vault.Current.Sentences;
        var answers = new Counted<AccessSentence>(said.Access);
        var linked = _vault.Read(said with { Access = answers });
        Assert.Same(answers, linked.Sentences.Access);
        var before = answers.Reads;
        ConnectingAccess connection = new(linked, _cursor, Contents, _now);

        Assert.Equal(12, connection.Rows.Count);
        Assert.InRange(answers.Reads - before, 0, answers.Count * 4);
    }

    [Fact]
    public void Connecting_does_not_try_every_other_folders_settings_on_each_login()
    {
        var small = Visits(4);
        var large = Visits(40);
        Assert.InRange(large, 1, small * 2);

        static int Visits(int count)
        {
            var folders = Enumerable.Range(1, count).Select(index => $"folder{index}").ToArray();
            var paths = folders.Select(folder => new Counted<string>([folder])).ToList();
            var items = folders.Select((folder, at) => new MappedItem($"item{at}", new EntryName(folder, $"Login {at}"), [], paths[at]) { Kind = ItemKind.Login }).ToList();
            var map = AccessMaps.Of("vault", [], items, folders);
            var contents = new VaultContents([], [.. folders.Select(folder => new ContentFolder(folder, folder, []))],
                [.. items.Select(item => new ContentItem(item.Id, item.Name!, item.Kind, item.Folders))], 0);
            var given = folders.Select((folder, at) => new AccessSentence($"said{at}", Who.AllAgents, AccessActions.Commands,
                new AccessPlace { Vault = "vault", Folder = folder, Outside = OutsideKind.Logins }, null, at % 2 == 0 ? AccessRule.Allow : AccessRule.Ask));
            var linked = map.Follow(AccessMaps.Over([AccessMaps.Known("vault")], given).Shown());
            ConnectingAccess connection = new(linked, _cursor, contents, _now);

            Assert.Equal(count / 2, connection.Rows.Count);
            return paths[0].Reads;
        }
    }

    [Fact]
    public void Checking_a_wide_yes_visits_the_restricted_folders_once()
    {
        var folders = Enumerable.Range(1, 80).Select(at => Vault with { Folder = $"folder{at}", Stages = StageKind.Any }).ToList();
        var chosen = new Counted<AccessPlace>([.. folders.Skip(1)]);
        var scope = SeenChoice.EveryProject with { Kind = SeenKind.Picked, AllProjects = false, Others = chosen };
        var left = scope.Narrowed(new ScopeKept(folders, [], HasPrivateKeys: false));

        Assert.Equal(folders.Skip(1), left.Places);
        Assert.InRange(chosen.Reads, 0, chosen.Count);
    }

    private sealed class Counted<T>(IReadOnlyList<T> all) : IReadOnlyList<T>
    {
        public int Count => all.Count;

        public int Reads { get; private set; }

        public T this[int index] => all[index];

        public IEnumerator<T> GetEnumerator()
        {
            foreach (var item in all)
            {
                Reads++;
                yield return item;
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private AccessPlace Vault => new() { Vault = _vault.Current.Vault };

    private ConnectingAccess Connecting(Who? who = null) => new(_vault.Current, who ?? _cursor, Contents, _now);

    private VaultContents Contents => VaultContents.Read(_vault.Vault);

    private void Turn(ScopeKind kind, bool isOn = true) => _vault.Keep(new AgentScopePage(_vault, Who.AllAgents, Contents).Turn(kind, isOn)(_vault.Current));

    private AccessRule Answer(Who who, AskedFor asked, AskedKey key) =>
        new AgentAsk(who, who.Name!, asked, [key]) { In = key == _database ? _vault.Place("keypaste-services", "dev") : null, What = "npm run migrate" }.Decide(_vault.Current, _now).Answer;

    private void Say(Who who, AccessActions actions, AccessRule answer, AccessPlace? place = null, RuledType? kind = null, AccessEnd? end = null) =>
        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), who, actions, place ?? Vault, kind, answer) { End = end }));

    private static string Line(AccessNode row) => $"{Word.Join(row.Name)}: {SettingWords.Answer(row.Answers[0])} {row.EndWords(_now)}".TrimEnd();

    /// <summary>What all agents may do unasked, one connected later has too, so it is told before and left out for one that asks each time.</summary>
    [Fact]
    public void What_all_agents_may_do_is_told_and_not_given_to_one_that_asks_each_time()
    {
        Turn(ScopeKind.ReadValues);
        Turn(ScopeKind.Everything);
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Answer(_cursor, AskedFor.Read, _database));
        Assert.Equal(["Read values: Without asking until you remove it"], Connecting().Rows.Select(Line));

        _vault.Keep(Connecting().AskEachTime());

        Assert.Equal(AccessRule.Block, Answer(_cursor, AskedFor.Read, _database));
        Assert.Equal(AccessRule.Ask, Answer(_cursor, AskedFor.Command, _login));
        Assert.Equal(AccessRule.Allow, Answer(_claude, AskedFor.Read, _database));
        Assert.False(Connecting().IsMore);
    }

    [Fact]
    public void Nothing_set_gives_nothing_more()
    {
        Assert.False(Connecting().IsMore);
        Assert.False(Connecting().ReadsMarked);
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Block);
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Ask);
        Assert.False(Connecting().IsMore);
        Turn(ScopeKind.ReadValues);
        Assert.Equal([ScopeKind.ReadValues], Connecting().Switches.Select(row => row.Kind));
    }

    /// <summary>A yes for all agents until the lock is over by the next one, and what they get after it isn't this agent's either.</summary>
    [Fact]
    public void Asking_each_time_holds_whatever_all_agents_get_later()
    {
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Allow, end: AccessEnd.AtLock);
        _vault.Keep(Connecting().AskEachTime());
        _vault.Keep(_vault.Current.Sentences.SinceUnlock(new HashSet<string>()));

        Turn(ScopeKind.ReadValues);
        Say(Who.AllAgents, AccessActions.Read | AccessActions.Use | AccessActions.Save | AccessActions.Edit | AccessActions.DeleteForever, AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Answer(_claude, AskedFor.Read, _database));
        Assert.Equal(AccessRule.Allow, Answer(_claude, AskedFor.Command, _database));

        // Reading stays off for it, as for a new tool.
        Assert.Equal(AccessRule.Block, Answer(_cursor, AskedFor.Read, _database));

        foreach (var asked in new[] { AskedFor.Command, AskedFor.Trash, AskedFor.DeleteForever })
        {
            Assert.Equal(AccessRule.Ask, Answer(_cursor, asked, _database));
        }
    }

    /// <summary>What the person later lets all agents have of one item, key, project or kind of field is narrower than its own ask for everything, and still not its.</summary>
    [Fact]
    public void Asking_each_time_holds_for_what_all_agents_get_later_in_one_place()
    {
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow);
        _vault.Keep(Connecting().AskEachTime());
        Turn(ScopeKind.ReadValues);
        var asking = _vault.Current.Sentences;
        var dev = _vault.Place("keypaste-services", "dev");
        AccessPlace[] places =
        [
            Vault with { InSight = true }, Vault with { Stages = StageKind.Any }, Vault with { Stages = StageKind.Development },
            Vault with { Project = dev.ProjectId, Names = new ProjectNames(dev.Project, null) },
            Vault with { Project = dev.ProjectId, Stage = dev.EnvironmentId, Names = new ProjectNames(dev.Project, dev.Environment) },
            Vault with { Item = _database.Item }, Vault with { Item = _database.Item, Field = _database.Field },
        ];

        foreach (var place in places)
        {
            Say(Who.AllAgents, AccessActions.Read | AccessActions.Use, AccessRule.Allow, place);
            Assert.Equal((AccessRule.Allow, AccessRule.Allow), (Answer(_claude, AskedFor.Read, _database), Answer(_claude, AskedFor.Command, _database)));
            Assert.Equal((AccessRule.Block, AccessRule.Ask), (Answer(_cursor, AskedFor.Read, _database), Answer(_cursor, AskedFor.Command, _database)));
            _vault.Keep(asking);
        }
    }

    /// <summary>A secret is never made without asking, so a yes for that alone gives nobody more and there is nothing to choose.</summary>
    [Fact]
    public void Letting_all_agents_make_secrets_gives_a_new_one_no_more()
    {
        Say(Who.AllAgents, AccessActions.Make, AccessRule.Allow);
        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (Answer(_claude, AskedFor.Add, _database), Answer(_cursor, AskedFor.Add, _database)));
        Assert.False(Connecting().IsMore);
    }

    /// <summary>An ask for everything of an agent's own would lift a never all agents have for everything.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Asking_each_time_lifts_no_never(bool isOwn)
    {
        Say(isOwn ? _cursor : Who.AllAgents, AccessActions.Read, AccessRule.Block);
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Allow);
        _vault.Keep(Connecting().AskEachTime());
        Assert.Equal(AccessRule.Block, Answer(_cursor, AskedFor.Read, _database));
        Assert.Equal(AccessRule.Ask, Answer(_cursor, AskedFor.Command, _database));
    }

    /// <summary>Reading a private key is refused to a new agent, so letting all agents ask for one is more, and asking each time leaves it refused.</summary>
    [Theory]
    [InlineData(AccessRule.Ask)]
    [InlineData(AccessRule.Allow)]
    public void A_private_key_all_agents_can_read_is_told_and_stays_refused(AccessRule answer)
    {
        Turn(ScopeKind.ReadValues);
        Say(Who.AllAgents, AccessActions.Read, answer, kind: _privateKey);
        var key = _database with { Kind = _privateKey };
        Assert.Equal(answer, Answer(_cursor, AskedFor.Read, key));
        Assert.Equal((AccessNodeKind.PrivateKeys, true), Assert.Single(Connecting().Rows) is var row ? (row.Kind, row.Answers.Contains(answer)) : default);
        _vault.Keep(Connecting().AskEachTime());
        Assert.Equal(AccessRule.Block, Answer(_cursor, AskedFor.Read, key));
    }

    [Fact]
    public void More_names_and_more_values_at_once_than_a_new_agents_are_told_and_kept_back()
    {
        Turn(ScopeKind.Everything);
        _vault.Keep(new AgentAccessTree(_vault, Who.AllAgents, Contents, _now).AskTogether(6)(_vault.Current));
        Assert.True(Sees(_cursor, _login));
        var more = Connecting();
        Assert.Equal([ScopeKind.Logins, ScopeKind.Notes, ScopeKind.Cards, ScopeKind.Others, ScopeKind.PrivateKeys], more.Switches.Select(row => row.Kind));
        Assert.Equal(6, more.MostTogether);

        _vault.Keep(more.AskEachTime());

        Assert.True(Sees(_claude, _login));
        Assert.False(Sees(_cursor, _login));
        Assert.True(Sees(_cursor, _database));
        Assert.Equal("All projects", SeenChoice.Of(_vault.Current, _cursor).Words());
        Assert.False(SeenChoice.IsLessThanNew(_vault.Current.Sentences, _cursor));
        Assert.Equal((6, SetRequestRules.DefaultFields), (_vault.Current.Sentences.MostTogether(_claude), _vault.Current.Sentences.MostTogether(_cursor)));
        Assert.False(Connecting().IsMore);

        // Its scope is its own from then on, whatever all agents find, until its page has it follow them again.
        _vault.Keep(new AgentScopePage(_vault, Who.AllAgents, Contents).Choose([_vault.Place("shopfront", "dev").ProjectId])(_vault.Current));
        Assert.True(Sees(_cursor, _database));
        AgentScopePage own = new(_vault, _cursor, Contents);
        Assert.True(own.IsOwn);
        _vault.Keep(own.FollowAll()(_vault.Current));
        Assert.Equal((false, false), (own.IsOwn, Sees(_cursor, _database)));
    }

    [Fact]
    public void Of_what_the_person_ticked_one_that_asks_each_time_sees_what_is_in_a_project()
    {
        Turn(ScopeKind.Projects, isOn: false);
        _vault.Keep(new AgentScopePage(_vault, Who.AllAgents, Contents).Pick([], [_login.Item!, _database.Item!])(_vault.Current));
        Assert.True(Sees(_cursor, _login));
        _vault.Keep(Connecting().AskEachTime());
        Assert.Equal((false, true), (Sees(_cursor, _login), Sees(_cursor, _database)));
    }

    /// <summary>The shared reading switch is offered again. The earlier Ask still decides commands before either choice is made.</summary>
    [Fact]
    public void An_agent_connected_again_still_asks_each_time()
    {
        Turn(ScopeKind.ReadValues);
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Allow);
        _vault.Keep(Connecting().AskEachTime());
        var rules = AgentRules.Defaults with { Sentences = _vault.Current.Sentences };
        rules = rules.Connecting("claude-code").Connecting("cursor").Disconnecting("cursor");
        _vault.Keep(rules.Sentences);
        var again = Connecting();
        Assert.Equal([ScopeKind.ReadValues], again.Switches.Select(row => row.Kind));
        Assert.DoesNotContain(again.Rows, row => row.Answers.Contains(AccessRule.Allow));
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Answer(_cursor, AskedFor.Command, _database), Answer(_claude, AskedFor.Command, _database)));

        _vault.Keep((rules with { Sentences = again.AskEachTime() }).Connecting("cursor").Sentences);
        Assert.False(Connecting().IsMore);
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Answer(_cursor, AskedFor.Command, _database), Answer(_claude, AskedFor.Command, _database)));
    }

    /// <summary>One without a name, or whose name was never connected, asks where all agents don't.</summary>
    [Fact]
    public void An_agent_no_tool_is_connected_as_asks_for_what_all_agents_get()
    {
        Turn(ScopeKind.ReadValues);
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow);
        var rules = AgentRules.Defaults with { Sentences = _vault.Current.Sentences };
        Core.Approval.AgentAccess unnamed = new(_vault.Current, rules, new AskingAgent(null, "conn-1"), [], _now);
        Assert.Equal(AccessRule.Ask, unnamed.Decide(AskedFor.Read, _database, null).Rule);
        Assert.Equal(AccessRule.Ask, new Core.Approval.AgentAccess(_vault.Current, rules, new AskingAgent("cursor", "conn-1"), [], _now).Decide(AskedFor.Read, _database, null).Rule);
    }

    /// <summary>Over many sets of sentences: whatever would be given beyond a new agent's is told, asking each time gives none of it and lifts nothing, and the others keep theirs.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Whatever_is_set_nothing_is_given_untold(int seed)
    {
#pragma warning disable CA5394 // The seed makes each run the same.
        Random pick = new(seed);
        Turn(ScopeKind.ReadValues);
        var start = _vault.Current;
        var (contents, asNew) = (Contents, Decided(start, _cursor));
        AccessPlace vault = Vault;
        var dev = _vault.Place("keypaste-services", "dev");
        AccessPlace[] places =
        [
            vault, vault, vault with { InSight = true }, vault with { InSight = true }, AccessPlace.Everywhere,
            vault with { Stages = StageKind.Any }, vault with { Stages = StageKind.Development }, vault with { Stages = StageKind.Production }, vault with { Stages = StageKind.None },
            vault with { Project = dev.ProjectId, Names = new ProjectNames(dev.Project, null) }, vault with { Project = dev.ProjectId, Stage = dev.EnvironmentId, Names = new ProjectNames(dev.Project, dev.Environment) },
            vault with { Item = _login.Item }, vault with { Item = _database.Item }, vault with { Item = _database.Item, Field = _database.Field }, vault with { Fields = FieldGroup.Passwords },
        ];
        AccessActions[] actions = [AccessActions.Read, AccessActions.Use, AccessActions.Read | AccessActions.Use, AccessActions.Save, AccessActions.Edit, AccessActions.DeleteForever, _tried.Aggregate((all, one) => all | one)];
        RuledType?[] kinds = [null, null, null, null, _privateKey, new(FieldType.Passkey), new(FieldType.OneTimeCode, SetupKey: true), new(FieldType.Certificate)];
        AccessRule[] held = [AccessRule.Ask, AccessRule.Block], answers = [AccessRule.Allow, AccessRule.Allow, AccessRule.Ask, AccessRule.Block];
        AccessEnd?[] ends = [null, null, AccessEnd.AtLock, AccessEnd.At(_now.AddHours(1))];
        var told = 0;

        for (var run = 0; run < 60; run++)
        {
            var access = start;

            foreach (var _ in Enumerable.Range(0, pick.Next(1, 6)))
            {
                var who = One<Who>([Who.AllAgents, Who.AllAgents, Who.AllAgents, _cursor, _claude]);
                var answer = One(who == _cursor ? held : answers);
                access = Read(access, access.With(new AccessSentence(AccessStatement.NewId(), who, One(actions), One(places), One(kinds), answer) { End = One(ends) }));
            }

            var says = string.Join('\n', access.Sentences.Access.Where(sentence => !sentence.IsDefault));
            ConnectingAccess connecting = new(access, _cursor, contents, _now);
            Assert.DoesNotContain(connecting.Rows, row => row.HasDifferentEnds);
            var asking = Read(access, connecting.AskEachTime());
            var (now, asks) = (Decided(access, _cursor), Decided(asking, _cursor));
            told += connecting.Rows.Count > 0 ? 1 : 0;

            foreach (var (what, answer) in now)
            {
                Assert.False(connecting.Rows.Count == 0 && what.Item == _database.Item && IsLooser(answer, asNew[what]), $"untold: {what}\n{says}");
                Assert.False(IsLooser(asks[what], answer), $"lifted: {what}\n{says}");
                Assert.False(IsLooser(asks[what], asNew[what]), $"given: {what}\n{says}");
            }

            foreach (var other in new[] { _claude, Who.AllAgents })
            {
                Assert.Equal(Decided(access, other), Decided(asking, other));
            }
        }

        Assert.InRange(told, 20, 60);

        T One<T>(T[] from) => from[pick.Next(from.Length)];
#pragma warning restore CA5394

        static LinkedAccess Read(LinkedAccess access, AccessSentences sentences) => ((IAccessReader)access).Read(sentences);

        static bool IsLooser(AccessRule one, AccessRule other) => DecidedRule.Strictness(one) < DecidedRule.Strictness(other);
    }

    private static readonly AccessActions[] _tried = [AccessActions.Read, AccessActions.Commands, AccessActions.Save, AccessActions.Edit, AccessActions.DeleteForever];

    // What an agent gets for each item in the vault, as each kind of value.
    private Dictionary<(string? Item, AccessActions Action, string Kind), AccessRule> Decided(LinkedAccess access, Who who) => (
        from key in new[] { _database, _login }
        from action in _tried
        from kind in RuledType.All
        select (What: (key.Item, action, kind.Token), access.Request(who, action, key.Item!, key.Field, kind)!.Decide(_now).Answer)).ToDictionary(each => each.What, each => each.Answer);

    private bool Sees(Who who, AskedKey key) => _vault.Current.Request(who, AccessActions.Read, key.Item!, key.Field, key.Kind)!.Sees(_now).Sight == Sight.Shown;
}
