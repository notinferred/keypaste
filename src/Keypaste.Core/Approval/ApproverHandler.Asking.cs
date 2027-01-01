using Keypaste.Core.Activity;
using Keypaste.Core.Agents;
using Keypaste.Core.Clients;

namespace Keypaste.Core.Approval;

/// <summary>What the asking agent says of itself, which only words the card.</summary>
/// <param name="Name">What it called itself, or null.</param>
/// <param name="Label">The name its connection was set up with, or null.</param>
/// <param name="Reason">Its words for why.</param>
internal readonly record struct Requester(string? Name, string? Label, string Reason);

/// <summary>A question the person allowed, which counts for a request only while the same question would still be asked.</summary>
/// <param name="Question">The question.</param>
/// <param name="Answer">What they answered.</param>
/// <param name="Pick">The name it settles when they picked the item (<see cref="AccessSentence.Picks"/>), or null.</param>
internal sealed record PersonsYes(AgentQuestion Question, CardAnswer Answer, string? Pick = null);

// What a card says of a request, all of it but the agent's own name for a key and its reason read from the vault, and what a yes keeps.
public sealed partial class ApproverHandler
{
    /// <summary>How a release a person approved, and allows until the vault locks, is recorded; what they allow follows.</summary>
    public const string KeptUntilLocked = "a person approved this request and, until the vault locks, allows more: ";

    /// <summary>How a release a person approved, and allows from then on, is recorded; what they allow follows.</summary>
    public const string KeptForLater = "a person approved this request and allows more: ";

    /// <summary>How a release a person approved, and allows until the run that asked ends, is recorded; what they allow follows.</summary>
    public const string KeptUntilItQuits = "a person approved this request and, until this tool quits, allows more: ";

    /// <summary>How many days ahead an expiry is said, as Settings has it.</summary>
    internal Func<int> ExpiryReminderDays { get; init; } = () => Settings.AppSettings.DefaultExpiryReminderDays;

    /// <summary>What the log says was given out, read for a card that tells keys apart by when each was last used.</summary>
    internal Func<AuditReleases> ReleasedBefore { get; init; } = () => new AuditReleases();

    /// <summary>A field or file of an item as a card names it, and after it each hidden field its value fills in, which a yes gives too.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="name">The item.</param>
    /// <param name="field">The field or file.</param>
    /// <param name="kind">The kind of value it holds.</param>
    /// <param name="isNotSecret">Whether the person's mark says it is not secret and nothing holds that mark back.</param>
    /// <param name="place">The environment asked for, or null when none was named.</param>
    /// <param name="givenAs">What the agent gets it as, or null for its own name.</param>
    internal IReadOnlyList<AskedKey> KeysOf(AgentAccess access, EntryName name, RequestSubject field, RuledType kind, bool isNotSecret, AskedPlace? place = null, string? givenAs = null)
    {
        var item = _source.ItemId(name);
        var facts = _source.Facts(name);
        List<AskedPlace> places = item is null ? [] : [.. access.Linked.StagesOf(item).Select(stage => access.Linked.PlaceNamed(stage.Project, stage.Stage))];
        var at = place ?? (places is [var only] ? only : null);
        var hasNamesake = access.Linked.HasNamesake(name, item);
        var hasNamesakeThere = hasNamesake && at is not null && access.Linked.HasNamesake(name, item, at.Stage);

        return
        [
            Key(field, kind, isNotSecret),
            .. field.IsAttachment || field.Name == CredentialFields.Totp
                ? []
                : _source.FilledFields(name, field.Name).Where(filled => filled.Field != "title").Select(filled => Key(filled.Field, new RuledType(filled.Type), false)),
        ];

        AskedKey Key(RequestSubject each, RuledType of, bool isMarked) => new(givenAs ?? each.Name, name.Title, item, each, of)
        {
            Where = name.GroupPath,
            Folder = name.GroupPath,
            HasNamesake = hasNamesake,
            HasNamesakeThere = hasNamesakeThere,
            In = at,
            Elsewhere = [.. places.Where(other => other != at)],
            IsOnlySecret = facts.Secrets is [var secret] && secret == each,
            Expires = facts.Expires,
            IsNotSecret = isMarked,
        };
    }

    /// <summary>One field of an item as it was decided.</summary>
    internal IReadOnlyList<AskedKey> KeysOf(AgentAccess access, EntryName name, RequestSubject field, DecidedRule decided, AskedPlace? place = null, string? givenAs = null) =>
        KeysOf(access, name, field, decided.Target, !decided.Unconfirmed && !field.IsAttachment && _source.IsNotSecret(name, field.Name), place, givenAs);

    /// <summary>Each field a reference leads through, and its source, as it was decided.</summary>
    internal IEnumerable<AskedKey> KeysOf(AgentAccess access, ReferenceSource source, DecidedRule decided) =>
        Links(source).Append((source.Item, source.Field)).SelectMany(link => KeysOf(access, link.Item, link.Field, decided));

    /// <summary>The question a request comes to.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="asked">What is asked for.</param>
    /// <param name="keys">Every key a yes would give or change.</param>
    /// <param name="requester">Who asks, in its own words.</param>
    internal AgentQuestion Question(AgentAccess access, AskedFor asked, IReadOnlyList<AskedKey> keys, Requester requester)
    {
        var released = asked is AskedFor.Pick or AskedFor.PickToRead ? ReleasedBefore() : null;
        List<AskedKey> each = [.. keys.DistinctBy(key => (key.Item, key.Field, key.Name)).Select(key => key with { LastUsed = key.Item is { } item ? released?.LastUseOf(item) : null })];
        AgentAsk ask = new(access.Who, access.Who.Name ?? requester.Name ?? string.Empty, asked, each)
        {
            Tool = access.Who.Name is { } named ? McpClientCatalog.Find(named)?.Id : null,
            In = each.Select(key => key.In).Distinct().ToList() is [var one] ? one : null,
            Maker = access.Asker.Maker,
            EndWithItsRun = access.EndWithItsRun,
            Reason = requester.Reason,
            At = _gate.Now,
            ExpiryReminderDays = ExpiryReminderDays(),
        };

        var canKeep = CanKeepFor(access);

        return new AgentQuestion(ask, access.Linked)
        {
            CanKeep = _source.KeepsRules && canKeep,
            NotKeptFor = !canKeep && access.IsForAnotherRun ? StandingOf(access.Rules, access.Who.Name!)?.Allows : null,
            IsRecognized = access.IsRecognized,
            CanBeConnected = !access.IsConnected && access.Asker.Maker.Check != MakerCheck.Differs,
            Asker = access.Asker,
            Versions = string.Join('\n', each.Select(key => key.Item is { } item && _source.ItemNamed(item) is { } held ? _source.Facts(held).Version : string.Empty)),
        };
    }

    /// <summary>Keeps what the person allowed from now on, exactly as their card said it, unless they said never to it since.</summary>
    /// <param name="yes">Their answer.</param>
    /// <returns>How the request is recorded, and how the operator's terminal says what was allowed lasts.</returns>
    internal (string Approved, string Lasting) Kept(PersonsYes yes)
    {
        var once = yes.Pick is null ? "a person approved this one request" : "a person picked this item and approved this one request";

        if (yes.Answer is not { Answer: ApprovalAnswer.AlwaysAllowed, Terms: { } terms })
        {
            return (once, " once");
        }

        var problem = Remember(
            held => terms.Yes.RunOf is not null && held.Agents.Any(agent => agent.Name == yes.Question.Asker?.Name && !agent.IsForARun)
                ? throw new InvalidOperationException("which program its settings are for changed meanwhile")
                : held with { Sentences = terms.Sentences.Aggregate(held.Sentences, (sentences, said) => Allowing(sentences, yes.Question.Access.Current, terms, said, yes.Pick)) },
            yes.Question.Asker);

        if (problem is not null)
        {
            AlwaysAllowNotKept?.Invoke(this, problem);
            return ($"{once}; keypaste could not keep Always allow: {problem}", " once");
        }

        var (kept, lasting) = terms.Yes switch
        {
            { Until: { } end } when end == AccessEnd.AtLock => (KeptUntilLocked, ", and until the vault locks"),
            { Until: null, RunOf: not null } => (KeptUntilItQuits, ", and until it quits"),
            _ => (KeptForLater, ", and from now on"),
        };
        return (kept + Word.Join(YesWords.Logged(terms, _gate.Now)), lasting);
    }

    private AccessSentences Allowing(AccessSentences sentences, LinkedAccess shown, YesTerms terms, AccessSentence said, string? pick)
    {
        if (!_source.TryLink(sentences, out var linked, out var failure))
        {
            throw new InvalidOperationException(Explain(failure));
        }

        if (terms.Yes.Ask.Decide(linked, _gate.Now).Answer == AccessRule.Block)
        {
            throw new InvalidOperationException("the person said never to it meanwhile");
        }

        if (!linked.IsUnchanged(shown, said.Who, said.Place, said.Kind, said.Actions) || !linked.StillOn(shown, said.Who, said.Place, said.Actions))
        {
            throw new InvalidOperationException("the setting changed while the request was open");
        }

        var earlier = sentences.Access
            .Where(other => (other.Who, other.Place, other.Actions, other.Kind, other.Answer, other.End) == (said.Who, said.Place, said.Actions, said.Kind, said.Answer, said.End))
            .SelectMany(other => other.Picks);

        return linked.With(said with { Picks = [.. (pick is null ? earlier : earlier.Append(pick)).Distinct(StringComparer.Ordinal).TakeLast(_mostPicks)] });
    }
}
