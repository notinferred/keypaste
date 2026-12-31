using Keypaste.Messages.Requests;

namespace Keypaste.Core.Agents;

/// <summary>
/// What an agent about to be connected in a vault would get there beyond what keypaste gives a new one, read from the sentences that
/// decide then, and the sentences that keep it from that.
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
    /// <param name="now">The time.</param>
    /// <param name="itemName">An item's name by its UUID, or null where it is gone.</param>
    public ConnectingAccess(LinkedAccess access, Who who, DateTimeOffset now, Func<string, string?> itemName)
    {
        ArgumentNullException.ThrowIfNull(access);

        (_access, _who, _now) = (access, who, now);
        AgentAccessPage page = new(access, who, isAlone: true, now, itemName);
        var reading = page.Doing(AccessActions.Read);
        List<AccessRow> rows = [.. page.CanUse(), .. reading, .. AgentAccessPage.Changes.SelectMany(page.Doing)];

        // A row for several kinds that have to be named says one answer for them all, so where they differ each has its own.
        var apart = rows.Where(row => IsNamed(row) && row.Kinds.Count > 1 && row.Excepted.Count > 0).ToList();
        var ofOneKind = page.Overrides().Where(row => row.IsWide && row.Kinds.Count == 1 && apart.Exists(whole => whole.Actions == row.Actions && whole.Kinds.Contains(row.Kinds[0]))).Select(row => row with { Name = [new Word(row.Kinds[0].Shown)] });

        // A row for everything says what holds for what the agent sees, so a yes that reaches only the rest is told by itself.
        var unseen = new AccessRows(access, access, who, isAlone: true, now, itemName).Probes(AccessRows.Shown)
            .Where(probe => AccessRows.IsLooser(probe.Now.Answer, probe.IfSeen.Answer) && IsMoreThanNew(probe.Now.Answer, probe.Action, probe.Kind))
            .Select(probe => ((probe.Action & AccessActions.Use) != 0 ? AccessActions.Use : probe.Action, probe.Now.Answer)).Distinct()
            .Select(given => new AccessRow([new Word("What it can’t see")], given.Item1, new AccessPlace { Vault = access.Vault }, [], who, given.Answer));
        Rows = [.. rows.Except(apart).Concat(ofOneKind).Where(row => row.Kinds.Count == 0 ? row.Answer == AccessRule.Allow : IsMoreThanNew(row.Answer, row.Actions, row.Kinds[0])).Concat(unseen)];
        ReadsMarked = reading[0] is { Answer: AccessRule.Ask, IsGiven: false };

        var seen = SeenChoice.Of(access, who);
        Sees = seen.Kind == SeenKind.All || seen.Folders.Count > 0 || seen.Items.Any(item => !access.StagesOf(item).Any()) ? seen : null;
        MostTogether = page.MostTogether > SetRequestRules.DefaultFields ? page.MostTogether : null;
    }

    /// <summary>What it may do without asking, and what has to be named that it may ask for where a new one is refused.</summary>
    public IReadOnlyList<AccessRow> Rows { get; }

    /// <summary>What it sees, where that is more than the projects.</summary>
    public SeenChoice? Sees { get; }

    /// <summary>How many values it may ask for in one request, where that is more than the default.</summary>
    public int? MostTogether { get; }

    /// <summary>Whether it reads keys marked not secret without asking, as a new one does.</summary>
    public bool ReadsMarked { get; }

    /// <summary>Whether it would get more than a new one does.</summary>
    public bool IsMore => Rows.Count > 0 || Sees is not null || MostTogether is not null;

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
        var nevers = said.Where(sentence => sentence is { Answer: AccessRule.Block, Kind: null } && AccessRows.IsWide(sentence.Place) && sentence.Place.Stages is null).OrderBy(sentence => sentence.End is not null).ToList();
        var asks = nevers.Where(never => never.End is null).Aggregate(_asked, (left, never) => left & ~never.Actions);
        var loosened = AccessRows.NamedKinds.Where(kind => said.Exists(sentence => sentence.Kind == kind && sentence.Answer != AccessRule.Block && (sentence.Actions & AccessActions.Read) != 0));

        List<AccessSentence> own =
        [
            .. asks == AccessActions.None ? [] : (IEnumerable<AccessSentence>)[Own(asks, null, AccessRule.Ask)],
            .. nevers.Select(never => Own(never.Actions, null, AccessRule.Block) with { End = never.End }),
            .. loosened.Select(kind => Own(AccessActions.Read, kind, AccessRule.Block)),
        ];
        var asking = own.Aggregate(kept, (sentences, sentence) => Read(sentences).With(sentence));

        if (MostTogether is not null)
        {
            asking = asking with { Together = [.. asking.Together.Where(sentence => sentence.Who != _who), new TogetherSentence(AccessStatement.NewId(), _who, SetRequestRules.DefaultFields)] };
        }

        return Sees is null ? asking : Read(asking).With(new SightSentence(AccessStatement.NewId(), _who, vault with { Stages = StageKind.None }, Sight.Unlisted));

        AccessSentence Own(AccessActions actions, RuledType? kind, AccessRule answer) => new(AccessStatement.NewId(), _who, actions, vault, kind, answer);
    }

    // What it was given itself, which a disconnected agent has none of, goes too.
    private AccessSentence WithoutMore(AccessSentence sentence) => sentence.IsDefault || sentence.Who != _who || !IsHere(sentence.Place) ? sentence
        : sentence.Answer == AccessRule.Allow ? sentence with { Actions = AccessActions.None }
        : sentence is { Answer: AccessRule.Ask, Kind.NamedOnly: true } ? sentence with { Actions = sentence.Actions & ~AccessActions.Read }
        : sentence;

    private bool IsHere(AccessPlace place) => place.Vault is null || string.Equals(place.Vault, _access.Vault, StringComparison.Ordinal);

    private LinkedAccess Read(AccessSentences sentences) => ((IAccessReader)_access).Read(sentences);

    // A new agent is asked about everything but the reading of what has to be named, which it is refused.
    private static bool IsMoreThanNew(AccessRule answer, AccessActions action, RuledType kind) =>
        answer == AccessRule.Allow || (answer == AccessRule.Ask && action == AccessActions.Read && kind.NamedOnly);

    private static bool IsNamed(AccessRow row) => row.Kinds.Count > 0 && row.Kinds[0].NamedOnly;
}
