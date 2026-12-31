using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What keypaste 1.0.2 refused is refused once its rules are sentences, and what it released asks.</summary>
[Trait("Level", "Unit")]
public sealed class AccessConversionTests
{
    private const string _vault = "v1";
    private const string _field = "API_KEY";

    private static readonly string?[] _named = [null, "claude-code", "codex", "never-mentioned"];
    private static readonly AccessActions[] _uses = [AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests];
    private static readonly EntryName[] _items = [new("env/dev", "STRIPE_KEY"), new("personal", "bank")];
    private static readonly RuledType _secret = new(FieldType.Secret);

    private static readonly ProjectRecord[] _records =
        [.. new[] { "shop", "blog", "unmentioned" }.Select((name, at) => new ProjectRecord($"project{at}", name, [new ProjectStageId($"dev{at}", "dev"), new ProjectStageId($"prod{at}", "prod")], []))];

    private static readonly AccessMap _map = AccessMaps.Of(
        _vault,
        _records,
        [
            Item("01", ItemKind.Login), Item("02", ItemKind.Login, "env:shop"), Item("03", ItemKind.Card), Item("04", ItemKind.Identity), Item("05", ItemKind.Card, "env:shop:prod"),
        ]);

    /// <summary>Each field asked for: its item, its name, its kind, the category it was in, and those whose never covers it now.</summary>
    private static readonly (string Item, RequestSubject Field, RuledType Kind, EarlierCategory Was, EarlierCategory[] Now)[] _asked =
    [
        ("01", "password", _secret, EarlierCategory.Password, [EarlierCategory.Password]),
        ("02", "password", _secret, EarlierCategory.Password, [EarlierCategory.Password]),
        ("01", "notes", new(FieldType.Note), EarlierCategory.Notes, [EarlierCategory.Notes]),
        ("01", CredentialFields.Totp, new(FieldType.OneTimeCode), EarlierCategory.OneTimeCode, [EarlierCategory.OneTimeCode]),
        ("01", RequestSubject.OfAttachment("a.txt"), new(FieldType.File), EarlierCategory.Attachment, [EarlierCategory.Attachment]),
        ("01", _field, _secret, EarlierCategory.Custom, [EarlierCategory.Custom]),
        ("02", _field, _secret, EarlierCategory.Variable, [EarlierCategory.Variable]),
        ("03", _field, _secret, EarlierCategory.Card, [EarlierCategory.Card, EarlierCategory.Custom]),
        ("03", "Shown", new(FieldType.Text), EarlierCategory.Custom, [EarlierCategory.Card, EarlierCategory.Custom]),
        ("04", _field, _secret, EarlierCategory.Identity, [EarlierCategory.Identity, EarlierCategory.Custom]),
        ("05", _field, _secret, EarlierCategory.Variable, [EarlierCategory.Variable]),
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void GeneratedSettings_KeepWhatIsRefused_AskAboutTheRest_AndGiveNoYes(int seed)
    {
        var random = new Random(seed);
        var (refused, released) = (0, 0);

        for (var round = 0; round < 500; round++)
        {
            var rules = Generated(random);
            var converted = Convert(rules);
            Assert.DoesNotContain(converted.Access, sentence => sentence.Answer == AccessRule.Allow);
            Assert.Equal(converted.Access.Count, converted.Access.Select(sentence => sentence.Id).Distinct().Count());
            Assert.Equal(converted.Access.Select(Alone), Convert(rules).Access.Select(Alone));
            var access = _map.Follow(converted.Reading());

            foreach (var agent in _named)
            {
                foreach (var (item, field, kind, was, now) in _asked)
                {
                    var before = Before(rules, agent, item, field, was);
                    var isRefused = Answer(rules, agent, item, field) is { } own ? own == AccessRule.Block : now.Any(category => Rule(rules, agent, category) == AccessRule.Block);
                    Assert.True(isRefused || before != AccessRule.Block, "a Block is left out of what is expected");

                    foreach (var action in _uses)
                    {
                        var isOff = action == AccessActions.Commands && rules.Agents.Any(held => held.Agent == agent && held.Run == false);
                        var expected = isRefused || isOff ? AccessRule.Block : AccessRule.Ask;
                        var answer = access.Request(Who.Asking(agent), action, item, field, kind)!.Decide(default).Answer;
                        Assert.True(answer == expected, $"{agent} gets {field.Key} of {item}: {action} is {answer}, not {expected}, under {string.Join("; ", rules.Rules)}; {string.Join("; ", rules.Answers)}; {string.Join("; ", rules.Agents)}");
                    }

                    refused += before == AccessRule.Block ? 1 : 0;
                    released += before == AccessRule.Allow ? 1 : 0;
                }
            }
        }

        Assert.True(refused > 1000 && released > 1000, $"{refused} refused, {released} released");
    }

    /// <summary>
    /// A value that wasn't saved was asked for under the rule for passwords, custom fields or variables, so where that refused it still does.
    /// Nothing else an agent can do is allowed either: 1.0.2 asked about each of them.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void GeneratedSettings_KeepWhatIsRefusedOfAMissingValue_AndAllowNoAct(int seed)
    {
        (string Item, string Field, EarlierCategory Was)[] missing =
        [
            ("01", "password", EarlierCategory.Password), ("01", "MISSING", EarlierCategory.Custom), ("03", "MISSING", EarlierCategory.Custom),
            ("04", "MISSING", EarlierCategory.Custom), ("02", "MISSING", EarlierCategory.Variable), ("05", "MISSING", EarlierCategory.Variable),
        ];
        var random = new Random(seed);
        var refused = 0;

        for (var round = 0; round < 500; round++)
        {
            var rules = Generated(random);
            var converted = Convert(rules);
            var access = _map.Follow(converted.Reading());

            foreach (var agent in _named)
            {
                foreach (var (item, field, was) in missing)
                {
                    var making = access.Request(Who.Asking(agent), AccessActions.Make, item, RequestSubject.OfField(field), _secret)!.Decide(default).Answer;
                    var wasRefused = Rule(rules, agent, was) == AccessRule.Block;
                    Assert.True(!wasRefused || making == AccessRule.Block, $"{agent} asks for a missing {field} of {item}: {making}, under {string.Join("; ", rules.Rules)}");
                    refused += wasRefused ? 1 : 0;
                }

                var ranNothing = rules.Agents.Any(held => held.Agent == agent && held.Run == false);
                Assert.Equal(
                    Rule(rules, agent, EarlierCategory.Variable) == AccessRule.Block || (ranNothing && !converted.Access.Any(said => said.Who == Who.Asking(agent) && said.Place.Fields == FieldGroup.ProjectKeys)),
                    access.RequestForNewItem(Who.Asking(agent), AccessActions.Make, "MISSING", _secret, ["env:shop"], []).Decide(default).Answer == AccessRule.Block);

                foreach (var (item, field, kind, _, _) in _asked)
                {
                    Assert.All(
                        Enum.GetValues<AccessActions>().Where(action => System.Numerics.BitOperations.IsPow2((int)action)),
                        action => Assert.NotEqual(AccessRule.Allow, access.Request(Who.Asking(agent), action, item, field, kind)!.Decide(default).Answer));
                }
            }

            Assert.All(converted.Access.Where(said => said.Place.Fields is FieldGroup.Passwords or FieldGroup.CustomFields or FieldGroup.ProjectKeys), said => Assert.True((said.Actions & AccessActions.Make) != 0));
        }

        Assert.True(refused > 1000, $"{refused} refused");
    }

    /// <summary>Every answer of the published 1.0.2 for the rules it sealed (UpgradeVaults/README.md), after the vault's upgrade.</summary>
    [Fact]
    public void RulesThe102ReleaseSealed_RefuseWhatItRefused_AndGiveNoYes()
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-rules").FullName;

        try
        {
            var written = Path.Combine(AppContext.BaseDirectory, "UpgradeVaults", "v1.0.2", "rules");
            var path = Path.Combine(directory, "vault.kdbx");
            File.Copy(Path.Combine(written, "vault.kdbx"), path);
            Assert.True(AgentRulesFile.TryReadFile(Path.Combine(written, "agents.toml"), out var read, out _, out var problem), problem);

            using var vault = ClaimedVault.Open(path, UpgradeFixture.Password);
            Dictionary<string, string> items = new(StringComparer.Ordinal);
            string[] homes = ["env/shop/.env", "env/shop/.env.prod"];

            foreach (var name in homes.Concat(["work/GitHub", "work/Stripe", "home/Visa", "home/Me"]))
            {
                items.Add(name, vault.EntryUuid(new EntryName(name[..name.LastIndexOf('/')], name[(name.LastIndexOf('/') + 1)..]))!.ToLowerInvariant());
            }

            VaultUpgrade.ConvertInMemory(vault);
            var identity = VaultIdentity.Of(directory, path);
            var converted = AccessConversion.Convert(
                read.Earlier!, AccessMaps.Known(vault, _vault, identity), vault.ReadAccessPlaces().Items);
            Assert.DoesNotContain(converted.Access, sentence => sentence.Answer == AccessRule.Allow);
            var access = LinkedAccess.Read(vault, identity, converted);
            Assert.Empty(access.Attention);
            var (refused, asked) = (0, 0);

            foreach (var line in File.ReadAllLines(Path.Combine(written, "answers.tsv")).Skip(1))
            {
                var cells = line.Split('\t');
                var (agent, name, field) = (cells[0].Length == 0 ? null : cells[0], cells[1], RequestSubject.Parse(cells[2]));

                if (homes.Contains(name) && !field.IsCustom)
                {
                    continue;
                }

                var item = homes.Contains(name) ? SplitVariable.IdOf(Guid.ParseExact(items[name], "N"), field.Name).ToString("N") : items[name];
                var kind = new RuledType(field switch { { IsAttachment: true } => FieldType.File, { Name: "notes" } => FieldType.Note, { Name: CredentialFields.Totp } => FieldType.OneTimeCode, _ => FieldType.Secret });
                var wasRefused = cells[3] == "Block";
                Assert.All(_uses, action => Assert.True(
                    access.Request(Who.Asking(agent), action, item, field, kind)!.Decide(default).Answer is var now && now != AccessRule.Allow && (!wasRefused || now == AccessRule.Block),
                    $"{line}: {action} is {now}"));
                refused += wasRefused ? 1 : 0;
                asked += wasRefused ? 0 : 1;
            }

            Assert.True(refused > 40 && asked > 40, $"{refused} refused, {asked} asked");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A Block on one-time codes also refuses using the setup key they are made from, for whoever it was set.</summary>
    [Fact]
    public void ABlockOnOneTimeCodes_CoversTheirSetupKey()
    {
        var access = _map.Follow(Convert(new EarlierRules(
            [new(null, EarlierCategory.OneTimeCode, AccessRule.Block), new("codex", EarlierCategory.OneTimeCode, AccessRule.Allow)], [new("codex", null)], [])));
        AccessRule Now(string agent, AccessActions action) => access.Request(Who.Agent(agent), action, "01", "GITHUB_2FA", new RuledType(FieldType.OneTimeCode, SetupKey: true))!.Decide(default).Answer;

        Assert.Equal((AccessRule.Block, AccessRule.Block), (Now("claude-code", AccessActions.Commands), Now("claude-code", AccessActions.Read)));
        Assert.Equal((AccessRule.Ask, AccessRule.Block), (Now("codex", AccessActions.Commands), Now("codex", AccessActions.Read)));
    }

    /// <summary>Once lifted, a never from a Block leaves what a new person's settings say.</summary>
    [Fact]
    public void ANeverFromABlock_CanBeLiftedByItself()
    {
        var converted = Convert(new EarlierRules([new(null, EarlierCategory.Password, AccessRule.Block), new(null, EarlierCategory.Variable, AccessRule.Block)], [], [])).Reading();
        var never = converted.Access.Single(sentence => sentence.Place.Fields == FieldGroup.Passwords);
        var access = _map.Follow(converted with { Access = [.. converted.Access.Where(sentence => sentence != never)] });

        Assert.Equal(AccessRule.Ask, access.Request(Who.AllAgents, AccessActions.Read, "01", "password", _secret)!.Decide(default).Answer);
        Assert.Equal(AccessRule.Block, access.Request(Who.AllAgents, AccessActions.Read, "02", _field, _secret)!.Decide(default).Answer);
    }

    /// <summary>A never from a Block that the person takes back in both rows its page has leaves nothing of it that no row shows.</summary>
    [Theory]
    [InlineData(nameof(EarlierCategory.Password), "01", "password")]
    [InlineData(nameof(EarlierCategory.Custom), "01", "MISSING")]
    public void ANeverFromABlock_IsLiftedWholeOnThePage(string blocked, string item, string field)
    {
        var category = Enum.Parse<EarlierCategory>(blocked);
        var access = _map.Follow(Convert(new EarlierRules([new(null, category, AccessRule.Block)], [], [])));

        access = _map.Follow(new AgentScopePage(access, Who.AllAgents, VaultContents.None).Turn(ScopeKind.ReadValues, isOn: true)(access));

        foreach (var isReading in new[] { false, true })
        {
            AgentAccessTree page = new(access, Who.AllAgents, VaultContents.None, default);
            var row = Assert.Single(isReading ? page.Under(page.Top().Single(each => each.Kind == AccessNodeKind.ReadValues)) : page.Top(), each => each.Place.Fields is not null && each.Said == AccessRule.Block);
            access = _map.Follow(page.Change(row, AccessRule.Ask).Write(access));
        }

        Assert.DoesNotContain(access.Sentences.Access, each => each.Place.Fields is not null && each.Answer == AccessRule.Block && (each.Actions & (AccessActions.Use | AccessActions.Read)) != 0);
        Assert.Equal(AccessRule.Ask, access.Request(Who.AllAgents, AccessActions.Make, item, RequestSubject.OfField(field), _secret)!.Decide(default).Answer);
    }

    /// <summary>An Always block for an attachment, which that keypaste named as a field spelled so, refuses both.</summary>
    [Fact]
    public void AnAnswerThatNamedTwoThings_RefusesBoth()
    {
        var spelled = RequestSubject.OfField("attachment:notes.txt");
        var file = RequestSubject.OfAttachment("notes.txt");
        var map = AccessMaps.Of(_vault, _records, [new MappedItem("01", _items[0], [], []) { Subjects = [spelled, file, "OTHER"] }]);
        var access = map.Follow(Convert(new EarlierRules([], [], [new("codex", "01", RequestSubject.Parse("attachment:notes.txt"), AccessRule.Block)])).Reading());
        AccessRule Of(RequestSubject field) => access.Request(Who.Agent("codex"), AccessActions.Read, "01", field, _secret)!.Decide(default).Answer;

        Assert.Equal((AccessRule.Block, AccessRule.Block, AccessRule.Ask), (Of(spelled), Of(file), Of("OTHER")));
    }

    [Fact]
    public void WhatNobodyChose_StartsAsANewPersonsDoes()
    {
        EarlierRules allowed = new(
            [new(null, EarlierCategory.Password, AccessRule.Allow), new("codex", EarlierCategory.Variable, AccessRule.Ask)],
            [new("codex", Run: true), new("cursor", Run: null)],
            [new EarlierAnswer("codex", "01", _field, AccessRule.Allow)]);

        Assert.Equal(AccessSentences.Defaults.Access, Convert(new EarlierRules([], [], [])).Access);
        Assert.Equal(AccessSentences.Defaults.Access, Convert(allowed).Access);
    }

    /// <summary>An agent that ran nothing runs nothing where a rule of its own asks either.</summary>
    [Fact]
    public void AnAgentsOwnRunTurnedOff_HoldsWhereARuleOfItsAsks()
    {
        var access = _map.Follow(Convert(new EarlierRules(
            [new(null, EarlierCategory.Variable, AccessRule.Block), new("codex", EarlierCategory.Variable, AccessRule.Ask)], [new("codex", Run: false)], [])).Reading());
        AccessRule Now(AccessActions action) => access.Request(Who.Agent("codex"), action, "02", _field, _secret)!.Decide(default).Answer;

        Assert.Equal((AccessRule.Block, AccessRule.Ask), (Now(AccessActions.Commands), Now(AccessActions.Read)));
    }

    /// <summary>A kept pattern shows each field exactly where the pattern reached it.</summary>
    [Theory]
    [InlineData("personal/*")]
    [InlineData("tag:env:shop")]
    [InlineData("tag:env:*:dev")]
    public void ANarrowerPattern_ShowsWhatItReachedAndNoMore(string pattern)
    {
        Assert.True(EntryExposure.TryCreate([pattern], out var exposure, out var error), error);
        MappedItem[] items =
        [
            new("01", _items[1], [], []), new("02", _items[0], ["env:shop"], []), new("03", _items[0], ["env:shop:prod"], []),
            new("04", _items[0], ["env:blog"], []), new("05", new EntryName("personal/deep", "x"), ["env:blog:prod"], []),
        ];
        var map = AccessMaps.Of(_vault, _records, items);
        var access = map.Follow(AccessMaps.Over([AccessMaps.Known(_vault)], []) with { Seen = [.. AccessSentences.Defaults.Seen, .. AccessConversion.Seen("codex", [pattern], _vault, isReached: true)] });

        Assert.All(items, item => Assert.All(new[] { _field, "password" }, field => Assert.Equal(
            exposure.Permits(item.Name!, item.Tags, field) ? Sight.Shown : Sight.Unlisted,
            access.Request(Who.Agent("codex"), AccessActions.Read, item.Id, RequestSubject.OfField(field), _secret)!.Sees(default).Sight)));
        Assert.Contains(items, item => exposure.Permits(item.Name!, item.Tags, _field));
    }

    [Fact]
    public void WhatAnAgentSees_IsKeptOnlyWhereItWasNarrowed()
    {
        Assert.Empty(AccessConversion.Seen("codex", [], _vault, isReached: true));
        Assert.Empty(AccessConversion.Seen("codex", ["**"], _vault, isReached: true));
        Assert.Empty(AccessConversion.Seen("codex", [EntryExposure.DefaultGlob], _vault, isReached: true));
        Assert.Throws<ArgumentException>(() => AccessConversion.Seen("codex", ["tag:nonsense"], _vault, isReached: true));

        var limited = AccessMaps.Over([AccessMaps.Known(_vault)], []) with { Seen = [.. AccessSentences.Defaults.Seen, .. AccessConversion.Seen("codex", ["**"], _vault, isReached: false)] };
        var access = AccessMaps.Of(_vault, _records, [new MappedItem("01", _items[0], ["env:shop"], [])]).Follow(limited);
        Sight Of(string agent) => access.Request(Who.Agent(agent), AccessActions.Read, "01", RequestSubject.OfField(_field), _secret)!.Sees(default).Sight;

        Assert.Equal((Sight.Unlisted, Sight.Shown), (Of("codex"), Of("claude-code")));
    }

    private static AccessSentences Convert(EarlierRules rules) => AccessConversion.Convert(rules, AccessMaps.Known(_vault), []);

    /// <summary>What 1.0.2 answered: by the answer kept for the field, then the agent's rule, then every agent's.</summary>
    private static AccessRule Before(EarlierRules rules, string? agent, string item, RequestSubject field, EarlierCategory category) =>
        Answer(rules, agent, item, field) ?? Rule(rules, agent, category);

    private static AccessRule? Answer(EarlierRules rules, string? agent, string item, RequestSubject field) =>
        rules.Answers.FirstOrDefault(answer => answer.Agent == agent && answer.Item == item && answer.Field == field)?.Rule;

    private static AccessRule Rule(EarlierRules rules, string? agent, EarlierCategory category) =>
        (rules.Rules.FirstOrDefault(rule => rule.Agent is not null && rule.Agent == agent && rule.Category == category)
            ?? rules.Rules.FirstOrDefault(rule => rule.Agent is null && rule.Category == category))?.Rule ?? AccessRule.Ask;

    /// <summary>A sentence without its list, which two records compare as one object.</summary>
    private static AccessSentence Alone(AccessSentence sentence) => sentence with { OtherFields = [] };

    private static MappedItem Item(string id, ItemKind kind, params string[] tags) => new(id, new EntryName("any", id), tags, []) { Kind = kind, Subjects = [_field] };

    private static EarlierRules Generated(Random random)
    {
        var scopes = from agent in _named.Take(3) from category in Enum.GetValues<EarlierCategory>() select (agent, category);
        var fields = from agent in _named.Skip(1).Take(2) from asked in _asked select (agent, asked.Item, asked.Field);

        return new(
            [.. scopes.Where(_ => random.Next(3) == 0).Select(scope => new EarlierRule(scope.agent, scope.category, (AccessRule)random.Next(3)))],
            [.. _named.Skip(1).Take(2).Select(agent => new EarlierRun(agent!, random.Next(3) switch { 0 => null, 1 => true, _ => false }))],
            [.. fields.Where(_ => random.Next(8) == 0).Select(each => new EarlierAnswer(each.agent!, each.Item, each.Field, random.Next(2) == 0 ? AccessRule.Allow : AccessRule.Block))]);
    }
}
