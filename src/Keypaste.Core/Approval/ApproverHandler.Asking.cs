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
/// <param name="IsPicked">Whether they picked the item among several of the name the agent gave.</param>
internal sealed record PersonsYes(AgentQuestion Question, CardAnswer Answer, bool IsPicked = false)
{
    /// <summary>How the request is recorded.</summary>
    internal string Approved => IsPicked ? "a person picked this item and approved this one request" : "a person approved this one request";
}

// What a card says of a request, all of it but the agent's own name for a key and its reason read from the vault.
public sealed partial class ApproverHandler
{
    /// <summary>How an earlier version recorded a release a person approved and allowed until the vault locked, which the activity log reads; what they allowed follows.</summary>
    public const string KeptUntilLocked = "a person approved this request and, until the vault locks, allows more: ";

    /// <summary>How an earlier version recorded a release a person approved and allowed from then on, which the activity log reads; what they allowed follows.</summary>
    public const string KeptForLater = "a person approved this request and allows more: ";

    /// <summary>How an earlier version recorded a release a person approved and allowed until the run that asked ended, which the activity log reads; what they allowed follows.</summary>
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
        var projects = item is null ? null : access.Linked.ProjectsNotOfFolder(item, name.GroupPath);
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
            ProjectsNotOfWhere = projects,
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
            Reason = requester.Reason,
            At = _gate.Now,
            ExpiryReminderDays = ExpiryReminderDays(),
        };

        return new AgentQuestion(ask)
        {
            IsRecognized = access.IsRecognized,
            IsConfirmed = access.HasItsYeses,
            Asker = access.Asker,
            ReadVersions = () => string.Join('\n', each.Select(key => key.Item is { } item && _source.ItemNamed(item) is { } held ? _source.Facts(held).Version : string.Empty)),
        };
    }
}
