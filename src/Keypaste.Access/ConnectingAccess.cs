namespace Keypaste.Access;

/// <summary>
/// What an agent about to be connected in a vault would get there beyond what keypaste gives a new one, read from the rows its page would
/// have, and the sentences that keep it from that.
/// </summary>
public sealed class ConnectingAccess
{
    // Everything an agent can ask for. Making a secret goes by using keys.
    private const AccessActions _asked =
        AccessActions.Read | AccessActions.Use | AccessActions.Save | AccessActions.Edit | AccessActions.Replace | AccessActions.DeleteForever;

    private readonly LinkedAccess _access;
    private readonly Who _who;
    private readonly DateTimeOffset _now;

    /// <param name="access">What decides.</param>
    /// <param name="who">The agent.</param>
    /// <param name="contents">What the vault holds.</param>
    /// <param name="now">The time.</param>
    public ConnectingAccess(LinkedAccess access, Who who, VaultContents contents, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(access);

        (_access, _who, _now) = (access, who, now);
        AgentAccessTree page = new(access, who, contents, now);
        var top = page.Top();
        List<AccessNode> given = [];
        foreach (var row in Widest(top).Concat(top.Where(row => row.Kind is AccessNodeKind.PrivateKeys or AccessNodeKind.ReadValues or AccessNodeKind.Changes)))
        {
            Tell(row);
        }

        Rows = [.. given.DistinctBy(row => (row.Key, row.Place.Names, row.End, row.EndsWithRunOf))];

        AgentScopePage scope = new(access, who, contents);
        Switches = [.. scope.Switches.Where(row => row.State != SwitchState.Off && row.Kind is not (ScopeKind.Everything or ScopeKind.Projects))];
        Picks = [.. scope.Picks.Where(pick => pick.Restriction is { } place
            ? place.Project is null && place.Names is null && place.Stages is null or StageKind.None
            : pick.IsFolder || !access.StagesOf(pick.Id).Any())];
        MostTogether = page.MostTogether > SetRequestRules.DefaultFields ? page.MostTogether : null;
        ReadsMarked = top.Any(row => row is { Kind: AccessNodeKind.ReadValues, Source: AccessSource.Default });

        // Production overlaps the projects, so a single answer for all projects covers that row too.
        IEnumerable<AccessNode> Widest(IReadOnlyList<AccessNode> rows)
        {
            var uses = rows.Where(row => row.Kind is not (AccessNodeKind.PrivateKeys or AccessNodeKind.ReadValues or AccessNodeKind.Changes)).ToList();
            return uses[0].Answer == AccessRule.Allow ? [uses[0]]
                : uses[1].Answer == AccessRule.Allow ? [uses[1], .. uses.Where(row => row.Kind is AccessNodeKind.Outside or AccessNodeKind.Other)]
                : uses.Skip(2);
        }

        void Tell(AccessNode row)
        {
            // Reading a private key, passkey or setup key is separate even when every ordinary read goes unasked.
            if (row.Kind == AccessNodeKind.ReadValues && (row.Answer == AccessRule.Allow || row.HasDifferentEnds))
            {
                Tell(page.NamedReads());
            }

            if (row.Kind != AccessNodeKind.Changes && (row.HasDifferentEnds || row is { Kind: AccessNodeKind.PrivateKeys, Answer: null }))
            {
                foreach (var part in page.DecidingRows(row))
                {
                    Tell(part);
                }

                return;
            }

            var before = given.Count;
            if (row.HasParts && (row.Answer != AccessRule.Allow || row.HasDifferentEnds))
            {
                foreach (var part in page.Under(row))
                {
                    Tell(part);
                }
            }

            if (given.Count == before && (row.Answers.Contains(AccessRule.Allow) || (row is { Actions: AccessActions.Read, Kinds.Count: > 0 } && row.Answers.Contains(AccessRule.Ask))))
            {
                given.Add(row);
            }
        }
    }

    /// <summary>What it may do without asking, and what has to be named that it may ask to read where a new one is refused.</summary>
    public IReadOnlyList<AccessNode> Rows { get; }

    /// <summary>The switches that are on beyond projects.</summary>
    public IReadOnlyList<ScopeSwitch> Switches { get; }

    /// <summary>The folders and items outside projects it finds.</summary>
    public IReadOnlyList<ScopePick> Picks { get; }

    /// <summary>How many values it may ask for in one request, where that is more than the default.</summary>
    public int? MostTogether { get; }

    /// <summary>Whether it reads keys marked not secret without asking, which a new one doesn't while reading is off.</summary>
    public bool ReadsMarked { get; }

    /// <summary>Whether it would get more than a new one does.</summary>
    public bool IsMore => Rows.Count > 0 || Switches.Count > 0 || Picks.Count > 0 || MostTogether is not null;

    /// <summary>
    /// The sentences once this agent alone asks each time for everything and gets no more than a new one, whatever all agents get now or
    /// later. What refuses it stays, also where only a never for all agents does, which an ask of its own would lift.
    /// </summary>
    /// <returns>The sentences to keep.</returns>
    /// <exception cref="InvalidOperationException">The person hasn't said which vault this is.</exception>
    public AccessSentences AskEachTime()
    {
        AccessPlace vault = new() { Vault = _access.Vault };
        var kept = _access.Sentences with { Access = [.. _access.Sentences.Access.Select(WithoutMore).Where(sentence => sentence.Actions != AccessActions.None)] };
        var said = kept.Access.Where(sentence => !sentence.IsDefault && !sentence.HasEnded && sentence.End?.HasPassed(_now) != true && IsHere(sentence.Place) && sentence.Who.Includes(_who)).ToList();

        // Those that end come last, since one that lasts takes their place.
        var nevers = said.Where(sentence => sentence is { Answer: AccessRule.Block, Kind: null, Place.IsPartOfAVault: false }).OrderBy(sentence => sentence.End is not null).ToList();
        var asks = nevers.Where(never => never.End is null).Aggregate(_asked, (left, never) => left & ~never.Actions);
        var loosened = RuledType.All.Where(kind => kind.NamedOnly && said.Exists(sentence => sentence.Kind == kind && sentence.Answer != AccessRule.Block && (sentence.Actions & AccessActions.Read) != 0));

        List<AccessSentence> own =
        [
            .. asks == AccessActions.None ? [] : (IEnumerable<AccessSentence>)[Own(asks, null, AccessRule.Ask)],
            .. nevers.Select(never => Own(never.Actions, null, AccessRule.Block) with { End = never.End }),
            .. loosened.Select(kind => Own(AccessActions.Read, kind, AccessRule.Block)),
        ];
        var asking = own.Aggregate(kept, (sentences, sentence) => Read(sentences).With(sentence));

        // Each choice is its own even when all agents have no more today.
        var most = Math.Min(asking.MostTogether(_who), SetRequestRules.DefaultFields);
        asking = asking with
        {
            Together = [.. asking.Together.Where(sentence => sentence.Who != _who), new TogetherSentence(AccessStatement.NewId(), _who, most)],
            Reading = [.. asking.Reading.Where(sentence => sentence.Who != _who), new ReadingSentence(AccessStatement.NewId(), _who, IsOn: false)],
        };

        // A scope of its own with the projects all agents have, since later changes of theirs would show it more.
        var linked = Read(asking);
        return SeenChoice.Of(linked, Who.AllAgents).InProjects(linked.Vault).Keep(linked, _who, linked.Places, Read);

        AccessSentence Own(AccessActions actions, RuledType? kind, AccessRule answer) => new(AccessStatement.NewId(), _who, actions, vault, kind, answer);
    }

    // What it was given itself, which a disconnected agent has none of, goes too.
    private AccessSentence WithoutMore(AccessSentence sentence) => sentence.IsDefault || sentence.Who != _who || !IsHere(sentence.Place) ? sentence
        : sentence.Answer == AccessRule.Allow ? sentence with { Actions = AccessActions.None }
        : sentence is { Answer: AccessRule.Ask, Kind.NamedOnly: true } ? sentence with { Actions = sentence.Actions & ~AccessActions.Read }
        : sentence;

    private bool IsHere(AccessPlace place) => place.Vault is null || string.Equals(place.Vault, _access.Vault, StringComparison.Ordinal);

    private LinkedAccess Read(AccessSentences sentences) => ((IAccessReader)_access).Read(sentences);
}
