using Keypaste.Core.Agents;
using Keypaste.Messages.Requests;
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
        _database = _vault.Key("keypaste-services", "dev", "DATABASE_URL");
        _vault.Key("keypaste-services", "production", "DATABASE_URL");
        _vault.Key("shopfront", "dev", "PORT");
        _login = _vault.Login("Work", "Northwind");
    }

    public void Dispose() => _vault.Dispose();

    private AccessPlace Vault => new() { Vault = _vault.Current.Vault };

    private ConnectingAccess Connecting(Who? who = null) => new(_vault.Current, who ?? _cursor, _now, _ => "Northwind");

    private AccessRule Answer(Who who, AskedFor asked, AskedKey key) =>
        new AgentAsk(who, who.Name!, asked, [key]) { In = key == _database ? _vault.Place("keypaste-services", "dev") : null, What = "npm run migrate" }.Decide(_vault.Current, _now).Answer;

    private void Say(Who who, AccessActions actions, AccessRule answer, AccessPlace? place = null, RuledType? kind = null, AccessEnd? end = null) =>
        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), who, actions, place ?? Vault, kind, answer) { End = end }));

    private static string Line(AccessRow row) => $"{Word.Join(row.Name)}: {row.AnswerWords} {row.EndWords(_now)}".TrimEnd();

    /// <summary>The fault itself: the only agent's page sets what all agents get, and one connected later had it untold.</summary>
    [Fact]
    public void What_the_only_agents_page_allowed_is_told_and_not_given_to_one_that_asks_each_time()
    {
        AgentAccessPage alone = new(_vault, _claude, isAlone: true, _now, _ => null);
        _vault.Keep(alone.Answer(alone.Doing(AccessActions.Read)[0], AccessRule.Allow, null)(_vault.Current));
        Assert.Equal(AccessRule.Allow, Answer(_cursor, AskedFor.Read, _database));
        Assert.Equal(["Read values into the conversation: Without asking until you remove it"], Connecting().Rows.Select(Line));

        _vault.Keep(Connecting().AskEachTime());

        Assert.Equal(AccessRule.Ask, Answer(_cursor, AskedFor.Read, _database));
        Assert.Equal(AccessRule.Ask, Answer(_cursor, AskedFor.Read, _login));
        Assert.Equal(AccessRule.Allow, Answer(_claude, AskedFor.Read, _database));
        Assert.False(Connecting().IsMore);
    }

    [Fact]
    public void Nothing_set_gives_nothing_more()
    {
        Assert.False(Connecting().IsMore);
        Assert.True(Connecting().ReadsMarked);
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Block);
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Ask);
        Assert.False(Connecting().IsMore);
    }

    /// <summary>A yes for all agents until the lock is over by the next one, and what they get after it isn't this agent's either.</summary>
    [Fact]
    public void Asking_each_time_holds_whatever_all_agents_get_later()
    {
        Say(Who.AllAgents, AccessActions.Use, AccessRule.Allow, end: AccessEnd.AtLock);
        _vault.Keep(Connecting().AskEachTime());
        _vault.Keep(_vault.Current.Sentences.SinceUnlock(new HashSet<string>()));

        Say(Who.AllAgents, AccessActions.Read | AccessActions.Use | AccessActions.Save | AccessActions.Edit | AccessActions.DeleteForever, AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Answer(_claude, AskedFor.Read, _database));
        Assert.Equal(AccessRule.Allow, Answer(_claude, AskedFor.Command, _database));

        foreach (var asked in new[] { AskedFor.Read, AskedFor.Command, AskedFor.Trash, AskedFor.DeleteForever })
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
            Assert.Equal((AccessRule.Ask, AccessRule.Ask), (Answer(_cursor, AskedFor.Read, _database), Answer(_cursor, AskedFor.Command, _database)));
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
        Say(Who.AllAgents, AccessActions.Read, answer, kind: _privateKey);
        var key = _database with { Kind = _privateKey };
        Assert.Equal(answer, Answer(_cursor, AskedFor.Read, key));
        Assert.Equal(answer, Assert.Single(Connecting().Rows).Answer);
        _vault.Keep(Connecting().AskEachTime());
        Assert.Equal(AccessRule.Block, Answer(_cursor, AskedFor.Read, key));
    }

    [Fact]
    public void More_names_and_more_values_at_once_than_a_new_agents_are_told_and_kept_back()
    {
        AgentAccessPage all = new(_vault, Who.AllAgents, isAlone: true, _now, _ => null);
        _vault.Keep(all.See(SeenChoice.Everything)(_vault.Current));
        _vault.Keep(all.AskTogether(6)(_vault.Current));
        Assert.True(Sees(_cursor, _login));
        var more = Connecting();
        Assert.Equal(("All items", 6), (more.Sees!.Words(), more.MostTogether));

        _vault.Keep(more.AskEachTime());

        Assert.True(Sees(_claude, _login));
        Assert.False(Sees(_cursor, _login));
        Assert.True(Sees(_cursor, _database));
        Assert.Equal("All projects", SeenChoice.Of(_vault.Current, _cursor).Words());
        Assert.False(SeenChoice.IsLessThanNew(_vault.Current.Sentences, _cursor));
        Assert.Equal((6, SetRequestRules.DefaultFields), (_vault.Current.Sentences.MostTogether(_claude), _vault.Current.Sentences.MostTogether(_cursor)));
        Assert.False(Connecting().IsMore);

        // What all agents are shown less of later, this one is too, and its page can end what is its own.
        _vault.Keep(all.See(new SeenChoice(SeenKind.Projects, false, new HashSet<string> { _vault.Place("shopfront", "dev").ProjectId }, new HashSet<string>(), new HashSet<string>()))(_vault.Current));
        Assert.False(Sees(_cursor, _database));
        AgentAccessPage own = new(_vault, _cursor, isAlone: false, _now, _ => null);
        Assert.True(own.HasOwnSight);
        _vault.Keep(own.FollowSight()(_vault.Current));
        Assert.False(own.HasOwnSight);
    }

    [Fact]
    public void Of_what_the_person_ticked_one_that_asks_each_time_sees_what_is_in_a_project()
    {
        AgentAccessPage all = new(_vault, Who.AllAgents, isAlone: true, _now, _ => null);
        _vault.Keep(all.See(new SeenChoice(SeenKind.Picked, false, new HashSet<string>(), new HashSet<string>(), new HashSet<string> { _login.Item!, _database.Item! }))(_vault.Current));
        Assert.True(Sees(_cursor, _login));
        _vault.Keep(Connecting().AskEachTime());
        Assert.Equal((false, true), (Sees(_cursor, _login), Sees(_cursor, _database)));
        Assert.Equal("1 item", SeenChoice.Of(_vault.Current, _cursor).Words());
    }

    /// <summary>After it is disconnected and connected again, what it was made to ask still asks, so there is nothing to choose.</summary>
    [Fact]
    public void An_agent_connected_again_still_asks_each_time()
    {
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow);
        _vault.Keep(Connecting().AskEachTime());
        var rules = AgentRules.Defaults with { Sentences = _vault.Current.Sentences };
        rules = rules.Connecting("claude-code").Connecting("cursor").Disconnecting("cursor").Connecting("cursor");
        _vault.Keep(rules.Sentences);
        Assert.False(Connecting().IsMore);
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Answer(_cursor, AskedFor.Read, _database), Answer(_claude, AskedFor.Read, _database)));
    }

    /// <summary>One without a name is never connected, and asks where all agents don't.</summary>
    [Fact]
    public void An_agent_without_a_name_asks_for_what_all_agents_get()
    {
        Say(Who.AllAgents, AccessActions.Read, AccessRule.Allow);
        var rules = AgentRules.Defaults with { Sentences = _vault.Current.Sentences };
        Core.Approval.AgentAccess unnamed = new(_vault.Current, rules, new AskingAgent(null, "conn-1"), [], _now);
        Assert.Equal(AccessRule.Ask, unnamed.Decide(AskedFor.Read, _database, null).Rule);
        Assert.Equal(AccessRule.Block, new Core.Approval.AgentAccess(_vault.Current, rules, new AskingAgent("cursor", "conn-1"), [], _now).Decide(AskedFor.Read, _database, null).Rule);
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
        var start = _vault.Current;
        AccessPlace vault = Vault;
        var dev = _vault.Place("keypaste-services", "dev");
        AccessPlace[] places =
        [
            vault, vault, vault with { InSight = true }, vault with { InSight = true }, AccessPlace.Everywhere,
            vault with { Stages = StageKind.Any }, vault with { Stages = StageKind.Development }, vault with { Stages = StageKind.Production }, vault with { Stages = StageKind.None },
            vault with { Project = dev.ProjectId, Names = new ProjectNames(dev.Project, null) }, vault with { Project = dev.ProjectId, Stage = dev.EnvironmentId, Names = new ProjectNames(dev.Project, dev.Environment) },
            vault with { Item = _login.Item }, vault with { Item = _database.Item }, vault with { Item = _database.Item, Field = _database.Field }, vault with { Fields = FieldGroup.Passwords },
        ];
        AccessActions[] actions = [AccessActions.Read, AccessActions.Use, AccessActions.Read | AccessActions.Use, AccessActions.Save, AccessActions.Edit, AccessActions.DeleteForever, AccessRows.Shown];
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
            ConnectingAccess connecting = new(access, _cursor, _now, _ => null);
            var asking = Read(access, connecting.AskEachTime());
            AccessRows rows = Rows(access, _cursor);
            var (now, asks, asNew) = (rows.Probes(AccessRows.Shown), Rows(asking, _cursor, rows).Probes(AccessRows.Shown, rows), Rows(start, _cursor, rows).Probes(AccessRows.Shown, rows));
            told += connecting.Rows.Count > 0 ? 1 : 0;

            foreach (var (index, probe) in now.Index())
            {
                var what = $"{probe.Spot} {probe.Action} {probe.Kind.Token}\n{says}";
                Assert.False(connecting.Rows.Count == 0 && (IsLooser(probe, asNew[index])), $"untold: {what}");
                Assert.False(IsLooser(asks[index], probe), $"lifted: {what}");
                Assert.False(IsLooser(asks[index], asNew[index]), $"given: {what}");
            }

            foreach (var other in new[] { _claude, Who.AllAgents })
            {
                var before = Rows(access, other);
                Assert.Equal(before.Probes(AccessRows.Shown).Select(probe => probe.Now.Answer), Rows(asking, other, before).Probes(AccessRows.Shown, before).Select(probe => probe.Now.Answer));
            }
        }

        Assert.InRange(told, 20, 60);

        T One<T>(T[] from) => from[pick.Next(from.Length)];
#pragma warning restore CA5394

        static LinkedAccess Read(LinkedAccess access, AccessSentences sentences) => ((IAccessReader)access).Read(sentences);

        static AccessRows Rows(LinkedAccess access, Who who, AccessRows? like = null) => new(access, access, who, isAlone: false, _now, _ => null, like?.Spots);

        static bool IsLooser(AccessProbe one, AccessProbe other) => AccessRows.IsLooser(one.Now.Answer, other.Now.Answer) || AccessRows.IsLooser(one.IfSeen.Answer, other.IfSeen.Answer);
    }

    private bool Sees(Who who, AskedKey key) => _vault.Current.Request(who, AccessActions.Read, key.Item!, key.Field, key.Kind)!.Sees(_now).Sight == Sight.Shown;
}
