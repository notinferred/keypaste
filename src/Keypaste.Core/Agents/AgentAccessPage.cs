using Keypaste.Messages.Requests;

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

    /// <summary>What adding and changing items is made of, in the order it is shown. Making and replacing secrets aren't here until agents can.</summary>
    public static IReadOnlyList<AccessActions> Changes { get; } = [AccessActions.Save, AccessActions.Edit, AccessActions.DeleteForever];

    /// <summary>Whether a page offers when an agent may suggest a setting, which none can yet.</summary>
    public static bool OffersSuggesting => false;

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
    public int OverrideCount => Overrides().Count + (HasOwnSight ? 1 : 0) + (HasOwnTogether ? 1 : 0) + (OffersSuggesting && HasOwnSuggest ? 1 : 0);

    /// <summary>Whether what it can see is set for it alone.</summary>
    public bool HasOwnSight => reader.Current.Sentences.Seen.Any(sentence => !sentence.IsDefault && !sentence.HasEnded && sentence.Who == who && IsHere(sentence.Place));

    /// <summary>Whether when it may suggest a setting is set for it alone.</summary>
    public bool HasOwnSuggest => reader.Current.Sentences.Suggestions.Any(sentence => sentence.Who == who);

    /// <summary>How many values it may ask for in one request.</summary>
    public int MostTogether => reader.Current.Sentences.MostTogether(who);

    /// <summary>Whether how many values it may ask for in one request is set for it alone.</summary>
    public bool HasOwnTogether => reader.Current.Sentences.Together.Any(sentence => sentence.Who == who);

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
    /// <returns>The change, which gives back the very sentences it was given where no way fits.</returns>
    public Func<LinkedAccess, AccessSentences> Ask(WhenItAsks when) => access =>
    {
        if (when == WhenItAsks.Picked || !CanChange)
        {
            return access.Sentences;
        }

        AccessPlace seen = new() { Vault = access.Vault, InSight = true };
        var whole = seen with { InSight = false };
        var every = whole with { Stages = StageKind.Any };
        var before = RowsOf(access);
        var rows = before.Using();
        var named = rows.Where(row => row is { IsGeneral: true, Kinds.Count: 0 }).ToList();
        List<(AccessActions Actions, AccessPlace Place, AccessRule Answer)[]> ways = when switch
        {
            WhenItAsks.EveryTime => [[(AccessActions.Use, whole, AccessRule.Ask)], [(AccessActions.Use, every, AccessRule.Ask)], [(AccessActions.Use, seen, AccessRule.Ask), (AccessActions.Use, every, AccessRule.Ask)]],
            WhenItAsks.Never => [[(AccessActions.Use, seen, AccessRule.Allow)]],
            _ => [[], [(AccessActions.Use, seen, AccessRule.Ask)]],
        };

        var privateKeys = rows.Single(row => row is { IsGeneral: true, Kinds.Count: > 0 });
        var wide = access.Sentences.Access.Where(sentence => IsMine(sentence) && sentence.Kind is null && AccessRows.IsWide(sentence.Place) && sentence.Place.Vault == access.Vault && (sentence.Actions & AccessActions.Commands) != 0).ToList();

        return Best(access, before, from writer in Writers from way in ways from written in Both(writer, way) select written, IsNamed, IsNamed, when == WhenItAsks.Never ? AccessRule.Allow : AccessRule.Ask,
            after => new AgentAccessPage(new Fixed(reader, after), who, isAlone, now, itemName).When() == when);

        // Then, where the choice alone would move private keys, what they get now is kept for them by name.
        IEnumerable<AccessSentences> Both(Who by, (AccessActions Actions, AccessPlace Place, AccessRule Answer)[] way)
        {
            yield return Write(by, way, isKept: false);
            yield return Write(by, way, isKept: true);
        }

        AccessSentences Write(Who by, (AccessActions Actions, AccessPlace Place, AccessRule Answer)[] way, bool isKept)
        {
            var cleared = wide.Aggregate(access.Sentences, (kept, sentence) => WithoutUse(kept, sentence, isKept));

            // An agent's own answer stands before all agents', so theirs for private keys is given to it as well.
            var given = isKept && by != Who.AllAgents && privateKeys.Answer == AccessRule.Allow
                ? privateKeys.Kinds.Aggregate(cleared, (kept, kind) => reader.Read(kept).With(new AccessSentence(AccessStatement.NewId(), by, Meant(AccessActions.Use, AccessRule.Allow), privateKeys.Place, kind, AccessRule.Allow) { End = privateKeys.End }))
                : cleared;
            return way.Aggregate(given, (kept, one) => reader.Read(kept).With(new AccessSentence(AccessStatement.NewId(), by, Meant(one.Actions, one.Answer), one.Place, null, one.Answer)));
        }

        // A never refuses private keys and the like too, and an ask holds them back. This choice says nothing of them, so it stays for those.
        AccessSentences WithoutUse(AccessSentences kept, AccessSentence sentence, bool isKept)
        {
            IReadOnlyList<RuledType> held = sentence.Answer switch
            {
                AccessRule.Block => AccessRows.NamedKinds,
                AccessRule.Ask when isKept && sentence.Place.Stages is not null => AccessRows.PrivateKeys,
                _ => [],
            };
            return held.Where(kind => !kept.Access.Any(one => one.Who == sentence.Who && one.Kind == kind && AccessRows.IsSame(one.Place, sentence.Place) && (one.Actions & AccessActions.Use) != 0))
                .Aggregate(Without(kept, sentence, AccessActions.Use), (left, kind) => reader.Read(left).With(sentence with { Id = AccessStatement.NewId(), Actions = AccessActions.Use, Kind = kind }));
        }

        bool IsNamed(AccessProbe probe) => named.Exists(row => before.IsOf(row, rows, probe, isNever: false));
    };

    /// <summary>
    /// The sentences once a row has another answer. It is written so that the engine gives it to all the row names and changes nothing
    /// else; where something else the person said stands in the way, the row names what that keeps.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <returns>The change, which gives back the very sentences it was given where no way fits.</returns>
    public Func<LinkedAccess, AccessSentences> Answer(AccessRow row, AccessRule answer, AccessEnd? end) => access =>
    {
        ArgumentNullException.ThrowIfNull(row);
        return !CanChange ? access.Sentences : Written(access, access.Sentences, row, answer, end, row.For == who ? [who, .. Writers] : Writers);
    };

    /// <summary>The sentences once a place has an answer of its own. An item's is for all of it, whatever was said of one field.</summary>
    /// <param name="place">The place.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <returns>The change, which gives back the very sentences it was given where no way fits.</returns>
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

    /// <summary>The sentences once it may ask for that many values in one request.</summary>
    /// <param name="most">How many.</param>
    /// <returns>The change.</returns>
    /// <exception cref="ArgumentOutOfRangeException">It is none, or more than a card shows.</exception>
    public Func<LinkedAccess, AccessSentences> AskTogether(int most)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(most, SetRequestRules.MaximumFields);
        var target = HasOwnTogether ? who : Writer;
        return access => !CanChange ? access.Sentences
            : access.Sentences with { Together = [.. access.Sentences.Together.Where(sentence => sentence.Who != target), new TogetherSentence(AccessStatement.NewId(), target, most)] };
    }

    /// <summary>The sentences once how many values this agent may ask for in one request goes by all agents again.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowTogether() => access =>
        access.Sentences with { Together = [.. access.Sentences.Together.Where(sentence => sentence.Who != who)] };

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

    /// <summary>The setting that keeps a change from fitting: the first one the person made without which it would.</summary>
    /// <param name="change">A change that gave back the very sentences it was given.</param>
    /// <returns>Its row and whether it is on the page of all agents and not on this one, or null where no one setting alone does.</returns>
    public (AccessRow Row, bool IsOfAllAgents)? InTheWay(Func<LinkedAccess, AccessSentences> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        List<(AccessRow Row, bool IsOfAllAgents)> settings = [.. Made(this).Select(row => (row, false))];

        if (!isAlone && who != Who.AllAgents)
        {
            settings.AddRange(Made(new AgentAccessPage(reader, Who.AllAgents, isAlone: true, now, itemName)).Select(row => (row, true)));
        }

        foreach (var setting in settings)
        {
            var without = reader.Read(Cleared(reader.Current.Sentences, setting.Row, setting.Row.For));

            if (!ReferenceEquals(change(without), without.Sentences))
            {
                return setting;
            }
        }

        return null;

        static IEnumerable<AccessRow> Made(AgentAccessPage page) => page.CanUse().Where(row => row.IsOwn).Concat(page.Overrides());
    }

    /// <summary>What a page's changes are for, unless a row says otherwise: the only agent's page sets what all agents have.</summary>
    private Who Writer => isAlone ? Who.AllAgents : who;

    // Who a change is written for, the first that does: the only agent's page is that of all agents too.
    private Who[] Writers => isAlone && who != Who.AllAgents ? [Who.AllAgents, who] : [who];

    // Read once for each set of sentences.
    private AccessRows Rows => (_read is { } read && ReferenceEquals(read.Access, reader.Current) ? read : (_read = (reader.Current, RowsOf(reader.Current))).Value).Rows;

    private AccessRows RowsOf(LinkedAccess access, IReadOnlyList<AccessSpot>? spots = null, AccessPlace? also = null) => new(reader, access, who, isAlone, now, itemName, spots, also);

    private AccessSentences Written(LinkedAccess access, AccessSentences kept, AccessRow row, AccessRule answer, AccessEnd? end, IReadOnlyList<Who> writers, bool isAdded = false)
    {
        var before = RowsOf(access, also: row.Place);
        var rows = (row.Actions & AccessActions.Use) != 0 ? before.Using() : before.Doing(row.Actions);

        // One added for an item is for its fields too, whatever they had.
        List<AccessRow> replaced = [.. rows.Where(other => other.Key == row.Key || (isAdded && other.Kinds.Count == 0 && (AccessRows.IsSame(other.Place, row.Place) || (row.Place is { Item: { } item, Field: null } && other.Place.Item == item))))];
        var others = rows.Except(replaced).ToList();
        var isNever = answer == AccessRule.Block || row.Answer == AccessRule.Block || replaced.Exists(other => other.Answer == AccessRule.Block);
        return Best(access, before, Ways(), IsNamed, probe => IsNamed(probe) && (answer == AccessRule.Block || !probe.Kind.NamedOnly || row.Kinds.Contains(probe.Kind)), answer, _ => true, IsHeld, probe => before.IsOf(row, others, probe, isNever: true), canBeIdle: isAdded || row.Answer == answer);

        bool IsNamed(AccessProbe probe) => before.IsOf(row, others, probe, isNever);

        // Of two rows that don't hold each other the stricter answers, so none of them is loosened past what the other says.
        bool IsHeld(AccessProbe probe, AccessRule next) => others.Exists(other => other.IsOwn && AccessRows.IsLooser(next, other.Answer)
            && before.IsOf(other, [], probe, other.Answer == AccessRule.Block) && !before.IsMoreExact(row with { IsOwn = true }, other, probe));

        IEnumerable<AccessSentences> Ways()
        {
            // Asking is what is left without an answer, but one the person adds shows beside what stops it, and one picked for reading in a row they added, or for one agent beside all, holds for the keys marked not secret too.
            if (answer == AccessRule.Ask && end is null && !isAdded && (row.Actions != AccessActions.Read || row.Answer == AccessRule.Ask || (row.IsGeneral && Writer == Who.AllAgents)))
            {
                yield return Writers.Aggregate(kept, (sentences, by) => Cleared(sentences, row, by));
            }

            foreach (var by in writers)
            {
                // An answer with an end sets a lasting one aside, and that one holds again after, unless it says the same and the end would be none.
                var cleared = Writers.Where(each => end is null ? each == by || by == Who.AllAgents : each == by).Aggregate(kept, (sentences, each) => Cleared(sentences, row, each, end is null ? null : answer));

                // An ask says nothing of private keys, so beside an all agents' never that it lifts, that one would still refuse them.
                if (answer == AccessRule.Ask && end is null && !isAdded && by == who)
                {
                    yield return Say(by, Writers.Aggregate(kept, (sentences, each) => Cleared(sentences, row, each)));
                }

                var written = Say(by, cleared);
                yield return written;

                if (by == who && isAlone && who != Who.AllAgents)
                {
                    yield return Kept(written);
                }
            }
        }

        AccessSentences Say(Who by, AccessSentences cleared) => (row.Kinds.Count == 0 ? [null] : row.Kinds.Cast<RuledType?>())
            .Aggregate(cleared, (sentences, kind) => reader.Read(sentences).With(new AccessSentence(AccessStatement.NewId(), by, Meant(row.Actions, answer), row.Place, kind, answer) { End = end }));

        // An agent's own answer beats all agents' for anything inside it, so what each more exact row says there is given to it as well.
        AccessSentences Kept(AccessSentences written)
        {
            var after = RowsOf(reader.Read(written), before.Spots).Probes(row.Actions, before);
            var lost = before.Probes(row.Actions).Where((probe, index) => probe.Now.Answer != after[index].Now.Answer && !IsNamed(probe)).ToList();
            return others.Where(other => other.IsOwn && lost.Exists(probe => before.IsMoreExact(other, row, probe)))
                .SelectMany(other => (other.Kinds.Count == 0 ? [null] : other.Kinds.Cast<RuledType?>()).Select(kind => new AccessSentence(AccessStatement.NewId(), who, Meant(other.Actions, other.Answer), other.Place, kind, other.Answer) { End = other.End }))
                .Aggregate(written, (sentences, sentence) => reader.Read(sentences).With(sentence));
        }
    }

    // The first way that gives the answer to everything named and moves nothing else; short of that, the one that gives it to most and moves nothing.
    private AccessSentences Best(LinkedAccess access, AccessRows before, IEnumerable<AccessSentences> ways, Func<AccessProbe, bool> isNamed, Func<AccessProbe, bool> isCounted, AccessRule answer, Func<LinkedAccess, bool> isRight, Func<AccessProbe, AccessRule, bool>? isHeld = null, Func<AccessProbe, bool>? isAsked = null, bool canBeIdle = true)
    {
        var probes = before.Probes(AccessRows.Shown);
        var named = probes.Select(isNamed).ToList();
        var counted = probes.Select(isCounted).ToList();
        (AccessSentences? Way, int Short) best = (null, int.MaxValue);

        foreach (var way in ways)
        {
            var read = reader.Read(way);
            var after = RowsOf(read, before.Spots).Probes(AccessRows.Shown, before);

            if (after.Where((probe, index) => (!named[index] && (IsMoved(probes[index], probes[index].Now, probe.Now) || IsMoved(probes[index], probes[index].IfSeen, probe.IfSeen)))
                || (AccessRows.IsLooser(probe.IfSeen.Answer, probes[index].IfSeen.Answer) && isHeld?.Invoke(probes[index], probe.IfSeen.Answer) == true)).Any())
            {
                continue;
            }

            var left = after.Where((probe, index) => counted[index] && probe.IfSeen.Answer != answer).Count();

            if (left < best.Short && isRight(read))
            {
                best = (way, left);
            }

            if (best.Short == 0)
            {
                break;
            }
        }

        // An answer that would reach none of what it is for changes nothing, though one the person adds shows beside what stops it, and one given again has another end.
        var unmet = probes.Where((probe, index) => counted[index] && probe.IfSeen.Answer != answer).Count();
        var isIdle = !canBeIdle && unmet > 0 && best.Short >= unmet;

        // A copy even where the way changes nothing, for the very sentences given say that none fits.
        return best.Way is { } found && !isIdle ? found with { } : access.Sentences;

        // Where the person has a place ask, private keys and passkeys that went unasked there ask too, and go unasked again with it.
        bool IsMoved(AccessProbe probe, AccessDecision was, AccessDecision now) => was.Answer != now.Answer
            && !((answer, was.Answer, now.Answer) is (AccessRule.Ask, AccessRule.Allow, AccessRule.Ask) or (AccessRule.Allow, AccessRule.Ask, AccessRule.Allow) && AccessRows.PrivateKeys.Contains(probe.Kind) && isAsked?.Invoke(probe) == true);
    }

    private static AccessSentences Cleared(AccessSentences sentences, AccessRow row, Who target, AccessRule? only = null) => sentences.Access
        .Where(sentence => !sentence.IsDefault && sentence.Who == target && (only is null || sentence.Answer == only) && AccessRows.IsSame(sentence.Place, row.Place) && (sentence.Kind is { } kind ? row.Kinds.Contains(kind) : row.Kinds.Count == 0))
        .Aggregate(sentences, (kept, sentence) => Without(kept, sentence, row.Actions));

    // Making a secret goes by using that place's keys and has no row, so what a sentence says of it goes with what it says of using them.
    private static AccessSentences Without(AccessSentences sentences, AccessSentence one, AccessActions actions) => sentences with
    {
        Access =
        [
            .. sentences.Access.Select(sentence => sentence.Id == one.Id ? sentence with { Actions = sentence.Actions & ~((actions & AccessActions.Use) != 0 ? actions | AccessActions.Make : actions) } : sentence)
                .Where(sentence => sentence.Actions != AccessActions.None),
        ],
    };

    // A yes to use keys is for commands alone, the only way there is; what asks or refuses is meant for any way.
    private static AccessActions Meant(AccessActions actions, AccessRule answer) => answer == AccessRule.Allow ? actions & ~AccessActions.WebRequests : actions;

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
