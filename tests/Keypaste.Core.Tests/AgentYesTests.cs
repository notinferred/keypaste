using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a card says a yes covers, what the sentences it writes let the engine answer, and what Activity says of it are one thing.</summary>
[Trait("Level", "Integration")]
public sealed class AgentYesTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 14, 5, 0, TimeSpan.FromHours(-6));
    private static readonly DateTimeOffset _six = new(2026, 12, 24, 18, 0, 0, TimeSpan.FromHours(-6));
    private static readonly Who _claude = Who.Agent("claude-code");
    private static readonly Who _other = Who.Agent("cursor");
    private static readonly RuledType _privateKey = new(FieldType.PrivateKey);

    private readonly AccessVault _vault = new();
    private readonly AskedKey _database;
    private readonly AskedKey _resend;
    private readonly AskedKey _production;
    private readonly AskedKey _signing;
    private readonly AskedKey _blog;
    private readonly AskedKey _cloudflare;

    public AgentYesTests()
    {
        _database = _vault.Key("shopfront", "dev", "DATABASE_URL");
        _resend = _vault.Key("shopfront", "dev", "RESEND_API_KEY");
        _production = _vault.Key("shopfront", "production", "DATABASE_URL");
        _signing = _vault.Key("shopfront", "dev", "SIGNING_KEY") with { Kind = _privateKey, Title = "release signing key" };
        _blog = _vault.Key("blog", "dev", "BLOG_TOKEN");
        _cloudflare = _vault.Login("Work", "Cloudflare DNS token");
    }

    public void Dispose() => _vault.Dispose();

    [Fact]
    public void A_commands_yes_naming_the_kind_of_one_field_has_its_own_removable_row()
    {
        var key = _vault.Key("shopfront", "dev", CredentialFields.Totp);
        var ask = Ask(AskedFor.Command) with { Keys = [key] };
        _vault.Keep(YesTerms.Of(new AgentYes(ask, YesSize.Key), _vault, _now));
        Assert.Equal(AccessRule.Allow, ask.Decide(_vault.Current, _now).Answer);

        AgentAccessTree page = new(_vault, _claude, VaultContents.Read(_vault.Vault), _now);
        var row = Assert.Single(page.Top(), row => string.Equals(row.Place.Item, key.Item, StringComparison.OrdinalIgnoreCase) && row.Place.Field == key.Field && row.Said == AccessRule.Allow);
        Assert.Contains(key.Kind, row.Kinds);
        _vault.Keep(page.Clear(row)(_vault.Current));
        Assert.Equal(AccessRule.Ask, ask.Decide(_vault.Current, _now).Answer);
    }

    public static TheoryData<AskedFor, YesSize, bool, bool, string> Yeses()
    {
        TheoryData<AskedFor, YesSize, bool, bool, string> all = [];

        foreach (var asked in new[] { AskedFor.Command, AskedFor.Read, AskedFor.Save, AskedFor.Pick })
        {
            foreach (var size in new[] { YesSize.Key, YesSize.Environment, YesSize.Project, YesSize.Projects, YesSize.Sight })
            {
                all.Add(asked, size, false, false, "keypaste locks");
                all.Add(asked, size, true, true, "18:00 today");
                all.Add(asked, size, false, true, "I remove it");
            }
        }

        return all;
    }

    /// <summary>Every yes a card can give, held against the engine: the rows are read as a person reads them, and each request in the vault is answered as they say.</summary>
    [Theory]
    [MemberData(nameof(Yeses))]
    public void TheEngineAnswersAsTheRowsSay(AskedFor asked, YesSize size, bool privateKeys, bool forAll, string until)
    {
        var ask = Ask(asked);

        if (!AgentYes.Sizes(ask, _vault, _now).Contains(size))
        {
            Assert.Contains((asked, size), NotOffered);
            return;
        }

        Assert.DoesNotContain((asked, size), NotOffered);
        var yes = AgentYes.First(ask, _vault, _now)! with
        {
            Size = size,
            WithPrivateKeys = privateKeys,
            ForAllAgents = forAll,
            Until = until switch { "keypaste locks" => AccessEnd.AtLock, "18:00 today" => AccessEnd.At(_six), _ => null },
        };
        var terms = YesTerms.Of(yes, _vault, _now);
        var rows = YesWords.Rows(terms, _now);
        var logged = Word.Join(YesWords.Logged(terms, _now));
        var kept = terms.Read(_vault);
        var rest = _vault.Read(kept.Sentences.SinceUnlock(new HashSet<string>(StringComparer.Ordinal)));

        Assert.Equal(until, Text(rows, YesPart.Until));
        AssertAnswers(kept, _now, rows, holds: true);
        AssertAnswers(kept, _six, rows, holds: until != "18:00 today");
        AssertAnswers(rest, _now, rows, holds: until != "keypaste locks");
        Assert.All(rows, row => Assert.Contains(Word.Join(row.Value), logged, StringComparison.OrdinalIgnoreCase));
        Assert.All(rows.Where(row => row.IsOn is not null), row => Assert.Contains($"{row.Label} {(row.IsOn == true ? "too" : "still asks")}", logged, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>An agent's own setting holds over what is said for all agents, so a yes for all of them isn't always one to its own request.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AYesForAllAgents_AnswersTheAgentThatAsked_UnlessItsOwnPageSaysOtherwise(bool hasItsOwn)
    {
        var ask = Ask(AskedFor.Command);

        if (hasItsOwn)
        {
            _vault.Keep(_vault.Current.With(new AccessSentence("own", ask.Who, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Stages = StageKind.Any }, null, AccessRule.Ask)));
        }

        var yes = AgentYes.First(ask, _vault, _now)!;
        Assert.True(yes.Answers(_vault, _now));

        var forAll = yes with { ForAllAgents = true };
        Assert.Equal(!hasItsOwn, forAll.Answers(_vault, _now));
        _vault.Keep(YesTerms.Of(forAll, _vault, _now));
        Assert.Equal(hasItsOwn ? AccessRule.Ask : AccessRule.Allow, ask.Decide(_vault.Current, _now).Answer);
    }

    private static IReadOnlyList<(AskedFor, YesSize)> NotOffered { get; } =
    [
        (AskedFor.Save, YesSize.Key),
        (AskedFor.Pick, YesSize.Environment), (AskedFor.Pick, YesSize.Project), (AskedFor.Pick, YesSize.Projects), (AskedFor.Pick, YesSize.Sight),
    ];

    private void AssertAnswers(LinkedAccess access, DateTimeOffset at, IReadOnlyList<YesRow> rows, bool holds)
    {
        var covered = Text(rows, YesPart.Covers);
        var (label, isForAll) = (rows[0].Label, Text(rows, YesPart.For) == "All agents");
        (AskedKey Key, string Project, string Environment)[] all =
        [
            (_database, "shopfront", "dev"), (_resend, "shopfront", "dev"), (_production, "shopfront", "production"),
            (_signing, "shopfront", "dev"), (_blog, "blog", "dev"), (_cloudflare, string.Empty, string.Empty),
        ];

        foreach (var (key, project, environment) in all)
        {
            var isNamed = covered.Contains(key.Title, StringComparison.Ordinal) && (project.Length == 0 || environment == "dev");
            var isInside = covered switch
            {
                "shopfront dev keys" or "shopfront dev" => project == "shopfront" && environment == "dev",
                "shopfront, all environments" or "shopfront" => project == "shopfront",
                "All projects" => project.Length > 0,
                "Everything it can see" => project.Length > 0,
                _ => isNamed,
            };
            var isUnnamedPrivateKey = key.Kind == _privateKey && !isNamed && !IsOn(rows, "Private keys and passkeys");

            foreach (var (who, isMeant) in new[] { (_claude, true), (_other, isForAll) })
            {
                foreach (var action in new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests, AccessActions.Save, AccessActions.Edit, AccessActions.Replace, AccessActions.DeleteForever })
                {
                    var isAnswered = Labels(action) == label || IsOn(rows, Labels(action));
                    var expected = holds && isMeant && isInside && isAnswered && !isUnnamedPrivateKey;
                    var answer = access.Request(who, action, key.Item!, key.Field, key.Kind)!.Decide(at).Answer;
                    Assert.True(expected == (answer == AccessRule.Allow), $"\"{label}: {covered}\" at {at:HH:mm} left {who.Name} {action} of {project} {environment} {key.Title} at {answer}");
                }
            }
        }

        foreach (var place in _vault.Places)
        {
            var answer = access.RequestForNewItem(_claude, AccessActions.Make, "password", new RuledType(FieldType.Secret), place.Tags, []).Decide(at).Answer;
            Assert.True(answer == AccessRule.Ask, $"\"{label}: {covered}\" left making in {place.Project} {place.Environment} at {answer}");
        }
    }

    private static string Labels(AccessActions action) => action switch
    {
        AccessActions.Read => "Read values",
        AccessActions.Commands => "Use",
        AccessActions.WebRequests => "Send web requests",
        AccessActions.Save => "Save keys it was given",
        AccessActions.Edit => "Move to Trash",
        AccessActions.Replace => "Replace secrets",
        _ => "Delete forever",
    };

    private static bool IsOn(IReadOnlyList<YesRow> rows, string label) => rows.Any(row => row.Label == label && row.IsOn == true);

    private static string Text(IReadOnlyList<YesRow> rows, YesPart part) => Word.Join(rows.Single(row => row.Part == part).Value);

    /// <summary>The second step has no Details, so a long name is whole there, the field at its end too.</summary>
    [Fact]
    public void ALongName_KeepsItsFieldInAYesForOneKey()
    {
        var ask = Ask(AskedFor.Command) with { In = null, Keys = [_cloudflare with { Title = "Cloudflare DNS token of the agency", IsOnlySecret = false }] };
        var terms = YesTerms.Of(AgentYes.First(ask, _vault, _now)!, _vault, _now);

        Assert.Equal("Cloudflare DNS token of the agency password", Word.Join(YesWords.Rows(terms, _now)[0].Value).Trim('“', '”'));
    }

    /// <summary>A private key goes to nothing but its own yes, and a card for one offers no larger size, since no larger one would answer it.</summary>
    [Fact]
    public void APrivateKey_IsOfferedOnItsOwn()
    {
        var ask = Ask(AskedFor.Command) with { Keys = [_signing] };

        Assert.Equal([YesSize.Key], AgentYes.Sizes(ask, _vault, _now));
        Assert.Equal("Use your release signing key?", AskWords.Of(ask).Question);
        _vault.Keep(YesTerms.Of(AgentYes.First(ask, _vault, _now)!, _vault, _now));
        Assert.Equal(AccessRule.Allow, ask.Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Ask, Ask(AskedFor.Command).Decide(_vault.Current, _now).Answer);
    }

    /// <summary>The step that allows an item for good names its folder where the card's question doesn't tell it from another of its title.</summary>
    [Fact]
    public void AYesForAnItemWithANamesake_NamesItsFolder()
    {
        Assert.Equal("Cloudflare DNS token", Covers(Ask(AskedFor.Pick)));
        Assert.Equal("Cloudflare DNS token in Work", Covers(Ask(AskedFor.Pick) with { Keys = [_cloudflare with { HasNamesake = true }] }));
        Assert.Equal("DATABASE_URL", Covers(Ask(AskedFor.Read) with { Keys = [_database with { Where = "first shop", HasNamesake = true }] }));
        Assert.Equal("DATABASE_URL in first shop", Covers(Ask(AskedFor.Read) with { Keys = [_database with { Where = "first shop", HasNamesake = true, HasNamesakeThere = true }] }));

        string Covers(AgentAsk ask) => Word.Join(YesWords.Rows(YesTerms.Of(AgentYes.First(ask, _vault, _now)! with { Size = YesSize.Key }, _vault, _now), _now)[0].Value);
    }

    /// <summary>A yes says nothing of making or replacing secrets, which its card doesn't show.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterAYesToUse_MakingAsks(bool forAll)
    {
        var yes = AgentYes.First(Ask(AskedFor.Command), _vault, _now)! with { ForAllAgents = forAll };
        var before = Hidden();
        _vault.Keep(YesTerms.Of(yes, _vault, _now));

        Assert.Equal(before, Hidden());
        Assert.Equal(AccessRule.Allow, Ask(AskedFor.Command).Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Ask, Ask(AskedFor.Add).Decide(_vault.Current, _now).Answer);

        List<AccessSentence> Hidden() => [.. _vault.Current.Sentences.Access.Where(sentence => (sentence.Actions & (AccessActions.Make | AccessActions.Replace)) != 0)];
    }

    /// <summary>A yes to use leaves making never where it was.</summary>
    [Fact]
    public void ANeverOnMaking_IsLeftAlone()
    {
        _vault.Keep(_vault.Current.With(new AccessSentence("never", Who.AllAgents, AccessActions.Make, new AccessPlace { Vault = _vault.Current.Vault, Stages = StageKind.Any }, null, AccessRule.Block)));
        var terms = YesTerms.Of(AgentYes.First(Ask(AskedFor.Command), _vault, _now)!, _vault, _now);
        _vault.Keep(terms);

        Assert.Equal(AccessRule.Block, Ask(AskedFor.Add).Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Allow, Ask(AskedFor.Command).Decide(_vault.Current, _now).Answer);
    }

    /// <summary>A wide yes doesn't reach an environment set to never, and the card says so.</summary>
    [Fact]
    public void AWideYes_SaysWhatItLeavesOut()
    {
        var production = _vault.Place("shopfront", "production");
        _vault.Keep(_vault.Current.With(new AccessSentence("never", _claude, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Project = production.ProjectId, Stage = production.EnvironmentId }, null, AccessRule.Block)));
        var terms = YesTerms.Of(AgentYes.First(Ask(AskedFor.Command), _vault, _now)! with { Size = YesSize.Project }, _vault, _now);

        Assert.Equal([production], terms.Still);
        Assert.Equal("except shopfront production", YesWords.Rows(terms, _now)[0].Except);
        Assert.Contains("except shopfront production", Word.Join(YesWords.Logged(terms, _now)), StringComparison.Ordinal);
        Assert.Empty(YesTerms.Of(terms.Yes with { Size = YesSize.Environment }, _vault, _now).Still);
    }

    /// <summary>An item's current code and a field of its own called <c>totp</c> are asked for by one name, and a yes for one is none for the other.</summary>
    [Theory]
    [InlineData(FieldType.OneTimeCode, FieldType.Secret)]
    [InlineData(FieldType.Secret, FieldType.OneTimeCode)]
    public void AYesForTheCode_IsNoneForAFieldOfThatName(FieldType given, FieldType other)
    {
        _vault.Keep(YesTerms.Of(AgentYes.First(Asking(given), _vault, _now)!, _vault, _now));

        Assert.Equal(AccessRule.Allow, Asking(given).Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Ask, Asking(other).Decide(_vault.Current, _now).Answer);

        AgentAsk Asking(FieldType type) => Ask(AskedFor.Read) with { In = null, Keys = [_cloudflare with { Field = CredentialFields.Totp, Kind = new RuledType(type) }] };
    }

    /// <summary>An agent without a name is held to what all agents are, so a lasting yes for it would be everyone's.</summary>
    [Fact]
    public void AnAgentWithoutAName_IsOfferedNoLastingYes()
    {
        Assert.Null(AgentYes.First(Ask(AskedFor.Command) with { Who = Who.AllAgents }, _vault, _now));
        Assert.NotNull(AgentYes.First(Ask(AskedFor.Command), _vault, _now));
    }

    [Theory]
    [InlineData(AskedFor.Add)]
    [InlineData(AskedFor.Trash)]
    [InlineData(AskedFor.DeleteForever)]
    [InlineData(AskedFor.Expire)]
    public void AYesForOneTime_IsOfferedNoLastingYes(AskedFor asked) => Assert.Null(AgentYes.First(Ask(asked), _vault, _now));

    [Theory]
    [InlineData(AskedFor.Command, YesSize.Environment)]
    [InlineData(AskedFor.Read, YesSize.Key)]
    [InlineData(AskedFor.Pick, YesSize.Key)]
    public void ACardStartsWith(AskedFor asked, YesSize size) => Assert.Equal(size, AgentYes.First(Ask(asked), _vault, _now)!.Size);

    [Fact]
    public void A_yes_whose_card_shows_no_switch_for_making_allows_none()
    {
        var dev = _vault.Place("shopfront", "dev");
        AccessPlace place = new() { Vault = _vault.Current.Vault, Project = dev.ProjectId, Stage = dev.EnvironmentId, Names = new ProjectNames(dev.Project, dev.Environment) };
        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), _claude, AccessActions.Make, place, null, AccessRule.Block)));
        var terms = YesTerms.Of(AgentYes.First(Ask(AskedFor.Command), _vault, _now)! with { Size = YesSize.Project }, _vault, _now);
        _vault.Keep(terms);
        _vault.Key("shopfront", "later", "PORT");

        Assert.Equal(AccessRule.Block, Making("dev"));
        Assert.Equal(AccessRule.Ask, Making("production"));
        Assert.Equal(AccessRule.Ask, Making("later"));

        AccessRule Making(string environment) => (Ask(AskedFor.Add) with { In = _vault.Place("shopfront", environment) }).Decide(_vault.Current, _now).Answer;
    }

    /// <summary>
    /// Environments another app made have no IDs yet, so a yes offers no size that would name one by its ID, and what it keeps reaches the
    /// key alone, never another environment without one.
    /// </summary>
    [Fact]
    public void WithoutIds_AYesNamesNoEnvironment()
    {
        using AccessVault vault = new();
        AskedKey In(string environment)
        {
            EntryName item = new("apps", $"MAIL_KEY {environment}");
            vault.Vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title, Password = "made up" });
            Assert.True(vault.Vault.AddTag(item, $"env:mail:{environment}"));
            return new AskedKey("password", item.Title, vault.Vault.EntryUuid(item), RequestSubject.OfField("password"), new RuledType(FieldType.Secret)) { Where = item.GroupPath, IsOnlySecret = true };
        }

        var (dev, staging) = (In("dev"), In("staging"));
        vault.Keep(vault.Current.Sentences);
        var ask = Ask(AskedFor.Command) with { In = new AskedPlace("mail", "dev", string.Empty, string.Empty), Keys = [dev] };

        var sizes = AgentYes.Sizes(ask, vault, _now);
        Assert.Contains(YesSize.Key, sizes);
        Assert.DoesNotContain(YesSize.Environment, sizes);
        Assert.DoesNotContain(YesSize.Project, sizes);

        vault.Keep(YesTerms.Of(AgentYes.First(ask, vault, _now)!, vault, _now));
        Assert.Equal(AccessRule.Allow, ask.Decide(vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Ask, (ask with { In = new AskedPlace("mail", "staging", string.Empty, string.Empty), Keys = [staging] }).Decide(vault.Current, _now).Answer);
    }

    /// <summary>A yes for keys from two environments covers both and no third, and its card says both.</summary>
    [Theory]
    [InlineData("blog", "dev", "shopfront dev and blog dev keys")]
    [InlineData("shopfront", "production", "shopfront dev and production keys")]
    public void AYesForTwoEnvironments_CoversBoth(string project, string environment, string covers)
    {
        var (other, left) = project == "blog" ? (_blog, _production) : (_production, _blog);
        var ask = Ask(AskedFor.Command) with { In = null, Keys = [_database with { In = _vault.Place("shopfront", "dev") }, other with { In = _vault.Place(project, environment) }] };

        Assert.Equal([YesSize.Environment], AgentYes.Sizes(ask, _vault, _now));
        var terms = YesTerms.Of(AgentYes.First(ask, _vault, _now)!, _vault, _now);
        Assert.Equal(covers, Text(YesWords.Rows(terms, _now), YesPart.Covers));
        _vault.Keep(terms);

        Assert.Equal(AccessRule.Allow, ask.Decide(_vault.Current, _now).Answer);
        Assert.Equal((AccessRule.Allow, AccessRule.Allow, AccessRule.Ask), (Of(_resend), Of(other), Of(left)));

        AccessRule Of(AskedKey key) => _vault.Current.Request(_claude, AccessActions.Commands, key.Item!, key.Field, key.Kind)!.Decide(_now).Answer;
    }

    /// <summary>The strictest environment holds for all of the keys, and one that is never used offers no Always allow.</summary>
    [Fact]
    public void ANeverInOneOfTwoEnvironments_HoldsForBoth()
    {
        var blog = _vault.Place("blog", "dev");
        var ask = Ask(AskedFor.Command) with { In = null, Keys = [_database with { In = _vault.Place("shopfront", "dev") }, _blog with { In = blog }] };
        _vault.Keep(_vault.Current.With(new AccessSentence("never", _claude, AccessActions.Use, new AccessPlace { Vault = _vault.Current.Vault, Project = blog.ProjectId, Stage = blog.EnvironmentId }, null, AccessRule.Block)));

        Assert.Equal(AccessRule.Block, ask.Decide(_vault.Current, _now).Answer);
        Assert.Equal(AccessRule.Block, (ask with { Keys = [.. ask.Keys.Reverse()] }).Decide(_vault.Current, _now).Answer);
    }

    [Fact]
    public void KeysFromThreeEnvironments_AndSeveralValues_AreOfferedNoLastingYes()
    {
        AskedKey[] keys = [_database with { In = _vault.Place("shopfront", "dev") }, _production with { In = _vault.Place("shopfront", "production") }, _blog with { In = _vault.Place("blog", "dev") }];

        Assert.Null(AgentYes.First(Ask(AskedFor.Command) with { In = null, Keys = keys }, _vault, _now));
        Assert.Null(AgentYes.First(Ask(AskedFor.Command) with { For = AskedFor.Read }, _vault, _now));
    }

    private AgentAsk Ask(AskedFor asked) => new(_claude, "Claude Code", asked, asked switch
    {
        AskedFor.Command => [_database, _resend],
        AskedFor.Save or AskedFor.Add => [new AskedKey("SESSION_SECRET", "SESSION_SECRET", null, "password", new RuledType(FieldType.Secret))],
        AskedFor.Pick => [_cloudflare],
        _ => [_database],
    })
    {
        In = asked == AskedFor.Pick ? null : _vault.Place("shopfront", "dev"),
        What = asked == AskedFor.Command ? "npm run migrate" : "Renamed",
        At = _now,
        KeyHasValue = false,
    };
}
