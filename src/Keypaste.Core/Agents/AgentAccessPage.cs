namespace Keypaste.Core.Agents;

/// <summary>
/// An agent's page, or the page of all agents, read from the sentences and answered by the engine: every row's answer is what a request
/// there would get for something it can see, and a change of a row gives back the sentences that make it so.
/// </summary>
/// <param name="reader">What decides.</param>
/// <param name="who">Whose page it is.</param>
/// <param name="isAlone">Whether it is the only agent, whose page then holds what all agents have as well.</param>
/// <param name="now">The time.</param>
/// <param name="itemName">An item's name by its UUID, or null where it is gone.</param>
public sealed class AgentAccessPage(IAccessReader reader, Who who, bool isAlone, DateTimeOffset now, Func<string, string?> itemName)
{
    private (LinkedAccess Access, AccessRows Rows)? _read;

    /// <summary>What adding and changing items is made of, in the order it is shown.</summary>
    public static IReadOnlyList<AccessActions> Changes { get; } = [AccessActions.Make, AccessActions.Save, AccessActions.Edit, AccessActions.Replace, AccessActions.DeleteForever];

    /// <summary>Whose page it is.</summary>
    public Who Who => who;

    /// <summary>Whether a change can be written: until the person says which vault this is, nothing is.</summary>
    public bool CanChange => reader.Current.MayBe.Count == 0;

    /// <summary>What can be used: each project or item with an answer of its own, then every other environment by kind, everything else, and what has to be named.</summary>
    /// <returns>The rows.</returns>
    public IReadOnlyList<AccessRow> CanUse() => Rows.Using();

    /// <summary>One thing an agent may do besides using keys: the answer everywhere, then each place that has its own.</summary>
    /// <param name="action">Reading, or one of <see cref="Changes"/>.</param>
    /// <returns>The rows, the one for everywhere first.</returns>
    public IReadOnlyList<AccessRow> Doing(AccessActions action) => Rows.Doing(action);

    /// <summary>What is written for this agent alone, for a page beside that of all agents.</summary>
    /// <returns>The rows.</returns>
    public IReadOnlyList<AccessRow> Overrides() => [.. new[] { AccessActions.Use, AccessActions.Read }.Concat(Changes).SelectMany(Rows.Own)];

    /// <summary>How many things this agent has that all agents don't.</summary>
    public int OverrideCount => Overrides().Count + (HasOwnSight ? 1 : 0) + (HasOwnSuggest ? 1 : 0);

    /// <summary>Whether what it can see is set for it alone.</summary>
    public bool HasOwnSight => reader.Current.Sentences.Seen.Any(sentence => !sentence.IsDefault && !sentence.HasEnded && sentence.Who == who && IsHere(sentence.Place));

    /// <summary>Whether when it may suggest a setting is set for it alone.</summary>
    public bool HasOwnSuggest => reader.Current.Sentences.Suggestions.Any(sentence => sentence.Who == who);

    /// <summary>When it asks, by what the rows for everything say.</summary>
    /// <returns>Which of the four.</returns>
    public WhenItAsks When()
    {
        var rows = CanUse().Where(row => row is { IsGeneral: true, Kinds.Count: 0 }).ToList();
        var (stages, rest) = (rows[..2].ToArray(), rows[2]);
        return stages switch
        {
            [{ Answer: AccessRule.Allow, End: null }, { Answer: AccessRule.Allow, End: null }] when rest is { Answer: AccessRule.Allow, End: null } => WhenItAsks.Never,
            [{ AsksOnce: true }, { AsksOnce: true }] when rest.Answer == AccessRule.Ask => WhenItAsks.PerProject,
            [{ Answer: AccessRule.Ask, AsksOnce: false }, { Answer: AccessRule.Ask, AsksOnce: false }] when rest.Answer == AccessRule.Ask => WhenItAsks.EveryTime,
            _ => WhenItAsks.Picked,
        };
    }

    /// <summary>The sentences once it asks so for everything. What the person set for one project, folder or item stays, and so does what has to be named.</summary>
    /// <param name="when">When it is to ask; <see cref="WhenItAsks.Picked"/> changes nothing.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Ask(WhenItAsks when) => access =>
    {
        if (when == WhenItAsks.Picked || !CanChange)
        {
            return access.Sentences;
        }

        AccessPlace seen = new() { Vault = access.Vault, InSight = true };
        var every = seen with { InSight = false, Stages = StageKind.Any };
        var before = RowsOf(access);
        var rows = before.Using();
        var named = rows.Where(row => row is { IsGeneral: true, Kinds.Count: 0 }).ToList();
        List<(AccessActions Actions, AccessPlace Place, AccessRule Answer)[]> ways = when switch
        {
            WhenItAsks.EveryTime => [[(AccessActions.Use, every, AccessRule.Ask)], [(AccessActions.Use, seen, AccessRule.Ask), (AccessActions.Use, every, AccessRule.Ask)]],
            WhenItAsks.Never => [[(AccessActions.Use | AccessActions.Make, seen, AccessRule.Allow)]],
            _ => [[], [(AccessActions.Use, seen, AccessRule.Ask)]],
        };

        // What is said of making alone stays, unless the choice is about making too.
        var cleared = access.Sentences.Access.Where(sentence => IsMine(sentence) && sentence.Kind is null && AccessRows.IsWide(sentence.Place) && sentence.Place.Vault == access.Vault && (sentence.Actions & AccessActions.Use) == AccessActions.Use)
            .Aggregate(access.Sentences, (kept, sentence) => Without(kept, sentence, sentence.Answer == AccessRule.Block ? AccessActions.Use : AccessActions.Use | AccessActions.Make));
        cleared = when != WhenItAsks.Never ? cleared
            : cleared.Access.Where(sentence => IsMine(sentence) && sentence.Kind is null && IsWhole(sentence.Place)).Aggregate(cleared, (kept, sentence) => Without(kept, sentence, AccessActions.Make));

        return Best(before, from writer in Writers from way in ways select Write(writer, way), IsNamed, probe => IsNamed(probe) && !probe.Kind.NamedOnly && probe.Action != AccessActions.Make, when == WhenItAsks.Never ? AccessRule.Allow : AccessRule.Ask,
            after => new AgentAccessPage(new Fixed(reader, after), who, isAlone, now, itemName).When() == when);

        AccessSentences Write(Who by, (AccessActions Actions, AccessPlace Place, AccessRule Answer)[] way) => way.Aggregate(cleared, (kept, one) =>
            reader.Read(kept).With(new AccessSentence(AccessStatement.NewId(), by, one.Actions, one.Place, null, one.Answer)));

        // Making goes by using, so it moves with it.
        bool IsNamed(AccessProbe probe) => named.Exists(row => before.IsOf(row, rows, probe, isNever: true) || (probe.Action == AccessActions.Make && before.IsOf(row with { Actions = AccessActions.Make }, rows, probe, isNever: true)));
    };

    /// <summary>
    /// The sentences once a row has another answer. It is written so that the engine gives it to all the row names and changes nothing
    /// else; where something else the person said stands in the way, the row names what that keeps.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Answer(AccessRow row, AccessRule answer, AccessEnd? end) => access =>
    {
        ArgumentNullException.ThrowIfNull(row);
        return !CanChange ? access.Sentences : Written(access, access.Sentences, row, answer, end, row.For == who ? [who, .. Writers] : Writers);
    };

    /// <summary>The sentences once a place has an answer of its own. An item's is for all of it, whatever was said of one field.</summary>
    /// <param name="place">The place.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Add(AccessPlace place, AccessRule answer, AccessEnd? end) => access =>
    {
        ArgumentNullException.ThrowIfNull(place);

        if (!CanChange)
        {
            return access.Sentences;
        }

        var fields = access.Sentences.Access.Where(sentence => place.Item is not null && place.Field is null && IsMine(sentence)
            && string.Equals(sentence.Place.Item, place.Item, StringComparison.Ordinal) && sentence.Place.Field is not null && (sentence.Kind is null || answer == AccessRule.Block));
        var whole = fields.Aggregate(access.Sentences, (kept, sentence) => Without(kept, sentence, AccessActions.Use));
        AccessRow row = new([], AccessActions.Use, place, [], Writers[0], answer) { IsOwn = true, Placed = access.Placed(who, place, null) };
        return Written(access, whole, row, answer, end, Writers, isAdded: true);
    };

    /// <summary>The sentences once a row has no answer of its own: making secrets goes by using the project's keys again, and an agent by all agents.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Remove(AccessRow row) => access => Writers.Aggregate(access.Sentences, (kept, by) => Cleared(kept, row, by));

    /// <summary>The sentences once it may suggest a setting then.</summary>
    /// <param name="when">When.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Suggest(SuggestWhen when) => access =>
    {
        var target = HasOwnSuggest ? who : Writer;
        return access.Sentences with { Suggestions = [.. access.Sentences.Suggestions.Where(sentence => sentence.Who != target), new SuggestSentence(AccessStatement.NewId(), target, when)] };
    };

    /// <summary>The sentences once it can see that and nothing else.</summary>
    /// <param name="seen">What it is to see.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> See(SeenChoice seen) => access =>
    {
        ArgumentNullException.ThrowIfNull(seen);
        return !CanChange ? access.Sentences : seen.Keep(access, HasOwnSight ? who : Writer, reader.Places, reader.Read);
    };

    /// <summary>The sentences once what this agent can see goes by all agents again.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowSight() => access =>
        access.Sentences with { Seen = [.. access.Sentences.Seen.Where(sentence => sentence.IsDefault || sentence.Who != who || !IsHere(sentence.Place))] };

    /// <summary>The sentences once when this agent may suggest a setting goes by all agents again.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowSuggest() => access =>
        access.Sentences with { Suggestions = [.. access.Sentences.Suggestions.Where(sentence => sentence.Who != who)] };

    /// <summary>What a page's changes are for, unless a row says otherwise: the only agent's page sets what all agents have.</summary>
    private Who Writer => isAlone ? Who.AllAgents : who;

    // Who a change is written for, the first that does: the only agent's page is that of all agents too.
    private Who[] Writers => isAlone && who != Who.AllAgents ? [Who.AllAgents, who] : [who];

    // Read once for each set of sentences.
    private AccessRows Rows => (_read is { } read && ReferenceEquals(read.Access, reader.Current) ? read : (_read = (reader.Current, RowsOf(reader.Current))).Value).Rows;

    private AccessRows RowsOf(LinkedAccess access, IReadOnlyList<AccessSpot>? spots = null, AccessPlace? also = null) => new(reader, access, who, isAlone, now, itemName, spots, also);

    private AccessSentences Written(LinkedAccess access, AccessSentences kept, AccessRow row, AccessRule answer, AccessEnd? end, IReadOnlyList<Who> writers, bool isAdded = false)
    {
        // What is asked of making where the row isn't about it.
        var making = (row.Actions & AccessActions.Use) != 0 ? AccessActions.Make : AccessActions.None;
        var before = RowsOf(access, also: row.Place);
        var rows = (row.Actions & AccessActions.Use) != 0 ? before.Using() : before.Doing(row.Actions);

        // One added for an item is for its fields too, whatever they had.
        List<AccessRow> replaced = [.. rows.Where(other => other.Key == row.Key || (isAdded && other.Kinds.Count == 0 && (AccessRows.IsSame(other.Place, row.Place) || (row.Place is { Item: { } item, Field: null } && other.Place.Item == item))))];
        var others = rows.Except(replaced).ToList();
        var isNever = answer == AccessRule.Block || row.Answer == AccessRule.Block || replaced.Exists(other => other.Answer == AccessRule.Block);
        return Best(before, Ways(), IsNamed, probe => IsNamed(probe) && probe.Action != making && (answer == AccessRule.Block || !probe.Kind.NamedOnly || row.Kinds.Contains(probe.Kind)), answer, _ => true, IsHeld);

        // Making goes by using, so it moves with it.
        bool IsNamed(AccessProbe probe) => before.IsOf(row, others, probe, isNever) || (probe.Action == making && before.IsOf(row with { Actions = AccessActions.Make }, others, probe, isNever));

        // Of two rows that don't hold each other the stricter answers, so none of them is loosened past what the other says.
        bool IsHeld(AccessProbe probe, AccessRule next) => others.Exists(other => other.IsOwn && AccessRows.IsLooser(next, other.Answer)
            && before.IsOf(other, [], probe, other.Answer == AccessRule.Block) && !before.IsMoreExact(row with { IsOwn = true }, other, probe));

        IEnumerable<AccessSentences> Ways()
        {
            // Asking is what is left without an answer, but one the person adds shows beside what stops it.
            if (answer == AccessRule.Ask && end is null && !isAdded)
            {
                yield return Writers.Aggregate(kept, (sentences, by) => Cleared(sentences, row, by));
            }

            foreach (var by in writers)
            {
                // An answer with an end sets a lasting one aside, and that one holds again after, unless it says the same and the end would be none.
                var cleared = Writers.Where(each => end is null ? each == by || by == Who.AllAgents : each == by).Aggregate(kept, (sentences, each) => Cleared(sentences, row, each, end is null ? null : answer));
                var written = (row.Kinds.Count == 0 ? [null] : row.Kinds.Cast<RuledType?>())
                    .Aggregate(cleared, (sentences, kind) => reader.Read(sentences).With(new AccessSentence(AccessStatement.NewId(), by, row.Actions, row.Place, kind, answer) { End = end }));
                yield return written;

                if (by == who && isAlone && who != Who.AllAgents)
                {
                    yield return Kept(written);
                }
            }
        }

        // An agent's own answer beats all agents' for anything inside it, so what each more exact row says there is given to it as well.
        AccessSentences Kept(AccessSentences written)
        {
            var after = RowsOf(reader.Read(written), before.Spots).Probes(row.Actions, before);
            var lost = before.Probes(row.Actions).Where((probe, index) => probe.Now.Answer != after[index].Now.Answer && !IsNamed(probe)).ToList();
            return others.Where(other => other.IsOwn && lost.Exists(probe => before.IsMoreExact(other, row, probe)))
                .SelectMany(other => (other.Kinds.Count == 0 ? [null] : other.Kinds.Cast<RuledType?>()).Select(kind => new AccessSentence(AccessStatement.NewId(), who, other.Actions, other.Place, kind, other.Answer) { End = other.End }))
                .Aggregate(written, (sentences, sentence) => reader.Read(sentences).With(sentence));
        }
    }

    // The first way that gives the answer to everything named and moves nothing else; short of that, the one that gives it to most and moves nothing.
    private AccessSentences Best(AccessRows before, IEnumerable<AccessSentences> ways, Func<AccessProbe, bool> isNamed, Func<AccessProbe, bool> isCounted, AccessRule answer, Func<LinkedAccess, bool> isRight, Func<AccessProbe, AccessRule, bool>? isHeld = null)
    {
        var probes = before.Probes(AccessRows.Every);
        var named = probes.Select(isNamed).ToList();
        var counted = probes.Select(isCounted).ToList();
        (AccessSentences? Way, int Short) best = (null, int.MaxValue);

        foreach (var way in ways)
        {
            var read = reader.Read(way);
            var after = RowsOf(read, before.Spots).Probes(AccessRows.Every, before);

            if (after.Where((probe, index) => (!named[index] && (probe.Now.Answer != probes[index].Now.Answer || probe.IfSeen.Answer != probes[index].IfSeen.Answer))
                || (AccessRows.IsLooser(probe.IfSeen.Answer, probes[index].IfSeen.Answer) && isHeld?.Invoke(probes[index], probe.IfSeen.Answer) == true)).Any())
            {
                continue;
            }

            var left = after.Where((probe, index) => counted[index] && probe.IfSeen.Answer != answer).Count() + (isRight(read) ? 0 : probes.Count);

            if (left < best.Short)
            {
                best = (way, left);
            }

            if (left == 0)
            {
                break;
            }
        }

        return best.Way ?? reader.Current.Sentences;
    }

    private static bool IsWhole(AccessPlace place) => AccessRows.IsWide(place) && place.Stages is null;

    // A yes or an ask for using keys takes making them with it, which goes by using them; a never on making stays until its own row is changed.
    private static AccessSentences Cleared(AccessSentences sentences, AccessRow row, Who target, AccessRule? only = null) => sentences.Access
        .Where(sentence => !sentence.IsDefault && sentence.Who == target && (only is null || sentence.Answer == only) && AccessRows.IsSame(sentence.Place, row.Place) && (sentence.Kind is { } kind ? row.Kinds.Contains(kind) : row.Kinds.Count == 0))
        .Aggregate(sentences, (kept, sentence) => Without(kept, sentence, row.Actions == AccessActions.Use && (sentence.Actions & AccessActions.Use) != 0 && sentence.Answer != AccessRule.Block ? row.Actions | AccessActions.Make : row.Actions));

    private static AccessSentences Without(AccessSentences sentences, AccessSentence one, AccessActions actions) => sentences with
    {
        Access =
        [
            .. sentences.Access.Select(sentence => sentence.Id == one.Id ? sentence with { Actions = sentence.Actions & ~actions } : sentence)
                .Where(sentence => sentence.Actions != AccessActions.None),
        ],
    };

    private bool IsMine(AccessSentence sentence) =>
        !sentence.IsDefault && !sentence.HasEnded && sentence.End?.HasPassed(now) != true && IsHere(sentence.Place) && (sentence.Who == who || (isAlone && sentence.Who == Who.AllAgents));

    private bool IsHere(AccessPlace place) => place.Vault is null || string.Equals(place.Vault, reader.Current.Vault, StringComparison.Ordinal);

    // Reads as the page's reader does, over other sentences.
    private sealed class Fixed(IAccessReader reader, LinkedAccess current) : IAccessReader
    {
        public LinkedAccess Current => current;

        public IReadOnlyList<AskedPlace> Places => reader.Places;

        public LinkedAccess Read(AccessSentences sentences) => reader.Read(sentences);
    }
}
