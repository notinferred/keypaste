namespace Keypaste.Core.Agents;

/// <summary>How much a yes covers.</summary>
public enum YesSize
{
    /// <summary>The keys asked for, and no other.</summary>
    Key = 0,

    /// <summary>The environment they are in.</summary>
    Environment = 1,

    /// <summary>Its project's environments, all of them.</summary>
    Project = 2,

    /// <summary>Every project in the vault.</summary>
    Projects = 3,

    /// <summary>Everything in the vault the agent can see.</summary>
    Sight = 4,

    /// <summary>Every project's production, which only a suggested setting names.</summary>
    Production = 5,

    /// <summary>Every project's other environments, which only a suggested setting names.</summary>
    Development = 6,
}

/// <summary>What Always allow keeps, as the person set it on the card's second step.</summary>
/// <param name="Ask">The request it answers.</param>
/// <param name="Size">How much it covers.</param>
public sealed record AgentYes(AgentAsk Ask, YesSize Size)
{
    /// <summary>Whether it covers private keys and passkeys, which nothing covers unnamed.</summary>
    public bool WithPrivateKeys { get; init; }

    /// <summary>Whether it is for all agents and not only the one that asked.</summary>
    public bool ForAllAgents { get; init; }

    /// <summary>When it ends, or null for when the person removes it.</summary>
    public AccessEnd? Until { get; init; } = AccessEnd.AtLock;

    /// <summary>The answer it keeps: without asking, or never where a suggested setting is a stricter one.</summary>
    public AccessRule Answer { get; init; } = AccessRule.Allow;

    /// <summary>The yes a card starts with, or null where Always allow has nothing to keep that would cover the request.</summary>
    /// <param name="ask">The request.</param>
    /// <param name="reader">What decides.</param>
    /// <param name="now">The time.</param>
    /// <returns>The yes.</returns>
    public static AgentYes? First(AgentAsk ask, IAccessReader reader, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var sizes = Sizes(ask, reader, now);
        var usual = ask.For switch
        {
            AskedFor.Read or AskedFor.Pick => YesSize.Key,
            _ => YesSize.Environment,
        };

        return sizes.Count == 0 ? null : Of(ask, sizes.Contains(usual) ? usual : sizes[0]);
    }

    /// <summary>The sizes a yes can have: each one that would answer this very request, so none is offered that doesn't.</summary>
    /// <param name="ask">The request.</param>
    /// <param name="reader">What decides.</param>
    /// <param name="now">The time.</param>
    /// <returns>The sizes, the smallest first.</returns>
    public static IReadOnlyList<YesSize> Sizes(AgentAsk ask, IAccessReader reader, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(reader);

        // Without a name of its own an agent is held to what all agents are, so its yes would be everyone's; and no sentence is written while the vault may be another.
        if (ask.Lasting == AccessActions.None || ask.IsMixed || ask.Who.Kind != AskerKind.Agent || reader.Current.MayBe.Count > 0)
        {
            return [];
        }

        IEnumerable<YesSize> all = ask.Places.Count switch
        {
            0 => [YesSize.Key, YesSize.Sight],
            1 => [YesSize.Key, YesSize.Environment, YesSize.Project, YesSize.Projects, YesSize.Sight],
            _ => [YesSize.Environment],
        };
        return [.. all.Where(size => (size != YesSize.Key || ask.Keys.All(key => key.Item is not null)) && Of(ask, size).Answers(reader, now))];
    }

    /// <summary>Whether it allows the very request it answers: an agent's own setting holds over what is said for all agents.</summary>
    /// <param name="reader">What decides.</param>
    /// <param name="now">The time.</param>
    /// <returns>Whether that request goes without asking from then on.</returns>
    public bool Answers(IAccessReader reader, DateTimeOffset now) => Ask.Decide(YesTerms.Of(this, reader, now).Read(reader), now).Answer == AccessRule.Allow;

    private static AgentYes Of(AgentAsk ask, YesSize size) => new(ask, size);
}

/// <summary>What a yes comes to in the open vault, which its card, its sentences and its line in Activity are all read from.</summary>
/// <param name="Yes">The yes.</param>
/// <param name="Sentences">The sentences to keep, the one about what was asked first.</param>
/// <param name="Still">The environments inside its size that a more exact setting keeps asking or refusing in.</param>
public sealed record YesTerms(AgentYes Yes, IReadOnlyList<AccessSentence> Sentences, IReadOnlyList<AskedPlace> Still)
{
    /// <summary>For a suggested setting, the answer in force until now, or null where it isn't one and the same all over its size.</summary>
    public AccessRule? Was { get; init; }

    private static readonly RuledType[] _privateKeys = [new(FieldType.PrivateKey), new(FieldType.Passkey)];

    /// <summary>Whether it can cover private keys and passkeys, a switch of its own.</summary>
    public bool OffersPrivateKeys => Yes is { Size: YesSize.Sight, Answer: AccessRule.Allow } && Yes.Ask.Lasting == AccessActions.Use;

    /// <summary>Works out what a yes comes to.</summary>
    /// <param name="yes">The yes.</param>
    /// <param name="reader">What decides.</param>
    /// <param name="now">The time.</param>
    /// <returns>What it comes to.</returns>
    public static YesTerms Of(AgentYes yes, IAccessReader reader, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(yes);
        ArgumentNullException.ThrowIfNull(reader);

        var ask = yes.Ask;
        List<AskedPlace> inside = yes.Size == YesSize.Key ? [] : [.. reader.Places.Where(place => IsInside(yes, place, reader.Current))];
        var places = PlacesOf(yes, reader.Current.Vault);
        List<AccessSentence> sentences = [.. places.Select(place => Say(ask.Lasting, place.Place, place.Kind, yes.Answer))];
        YesTerms terms = new(yes, sentences, []);

        if (terms.OffersPrivateKeys && yes.WithPrivateKeys)
        {
            sentences.AddRange(_privateKeys.SelectMany(kind => places.Select(place => Say(ask.Lasting, place.Place, kind, yes.Answer))));
        }

        var after = terms.Read(reader);

        return terms with
        {
            Still = yes.Size is YesSize.Key or YesSize.Environment
                ? []
                : [.. inside.Where(place => AnswerAt(after, place, ask.Lasting) != yes.Answer)],
            Was = ask.For == AskedFor.Setting && inside.Select(place => AnswerAt(reader.Current, place, ask.Lasting)).Distinct().ToList() is [var was] ? was : null,
        };

        AccessSentence Say(AccessActions actions, AccessPlace place, RuledType? kind, AccessRule answer) =>
            new(AccessStatement.NewId(), yes.ForAllAgents ? Who.AllAgents : ask.Who, actions, place, kind, answer) { End = yes.Until };

        AccessRule AnswerAt(LinkedAccess access, AskedPlace place, AccessActions action) =>
            access.RequestForNewItem(ask.Who, action == AccessActions.Use ? AccessActions.Commands : action, RequestSubject.OfField("password"), new RuledType(FieldType.Secret), place.Tags, []).Decide(now).Answer;
    }

    /// <summary>What decides once these sentences are kept.</summary>
    /// <param name="reader">What reads them.</param>
    /// <returns>What decides.</returns>
    public LinkedAccess Read(IAccessReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return Sentences.Aggregate(reader.Current, (access, sentence) => reader.Read(access.With(sentence)));
    }

    private static IReadOnlyList<(AccessPlace Place, RuledType? Kind)> PlacesOf(AgentYes yes, string? vault)
    {
        var places = yes.Ask.Places;
        return yes.Size switch
        {
            YesSize.Key => [.. yes.Ask.Keys.Select(key => (new AccessPlace { Vault = vault, Item = key.Item, Field = key.Field }, NamesKind(key) ? key.Kind : (RuledType?)null))],
            YesSize.Environment => [.. places.Select(at => (new AccessPlace { Vault = vault, Project = at.ProjectId, Stage = at.EnvironmentId, Names = new ProjectNames(at.Project, at.Environment) }, (RuledType?)null))],
            YesSize.Project => [(new AccessPlace { Vault = vault, Project = places[0].ProjectId, Names = new ProjectNames(places[0].Project, null) }, null)],
            YesSize.Projects => [(new AccessPlace { Vault = vault, Stages = StageKind.Any }, null)],
            YesSize.Production => [(new AccessPlace { Vault = vault, Stages = StageKind.Production }, null)],
            YesSize.Development => [(new AccessPlace { Vault = vault, Stages = StageKind.Development }, null)],
            _ => [(new AccessPlace { Vault = vault, InSight = true }, null)],
        };
    }

    // An item's current code and a field of its own called totp are asked for by one name.
    private static bool NamesKind(AskedKey key) => key.Kind.NamedOnly || key.Field is { IsAttachment: false, Name: CredentialFields.Totp };

    private static bool IsInside(AgentYes yes, AskedPlace place, LinkedAccess access) => yes.Size switch
    {
        YesSize.Environment => yes.Ask.Places.Any(at => string.Equals(place.EnvironmentId, at.EnvironmentId, StringComparison.Ordinal)),
        YesSize.Project => string.Equals(place.ProjectId, yes.Ask.Places[0].ProjectId, StringComparison.Ordinal),
        YesSize.Production => access.IsProduction(place.EnvironmentId),
        YesSize.Development => !access.IsProduction(place.EnvironmentId),
        _ => true,
    };
}
