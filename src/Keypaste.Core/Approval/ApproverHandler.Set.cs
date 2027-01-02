using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

// A linked set: fields of one item and of the items find_access links to it, asked about whole and released whole or not at all.
public sealed partial class ApproverHandler
{
    /// <summary>Decides an agent's linked set, always asking a person, and releases every field or none.</summary>
    /// <param name="request">What the agent asked for, its anchor first.</param>
    /// <param name="asker">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The decision, and the values only when the person allowed the set once.</returns>
    /// <remarks>
    /// The order is the single request's, for every field: resolve, re-check what the agent may see, check each item is the anchor or
    /// one <see cref="AccessIndex.LinksOf"/> links to it among the items the exposure admits, refuse the whole set for any field a
    /// type's rule blocks or a refusal holds back, then ask, whatever the rules allow, and read last. No rule releases a set (docs/security-model.md law 2).
    /// </remarks>
    public async ValueTask<SetReply> RequestSetAsync(SetRequest request, AskingAgent asker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(asker);

        List<string> items = [];
        var reply = await DecideSetAsync(request, asker, items, allowed: null, cancellationToken).ConfigureAwait(false);

        return reply with { Items = items };
    }

    /// <summary>Decides a set as <see cref="RequestSetAsync"/> does, adding each item it resolves to <paramref name="items"/> by its UUID.</summary>
    private async ValueTask<SetReply> DecideSetAsync(SetRequest request, AskingAgent asker, List<string> items, PersonsYes? allowed, CancellationToken cancellationToken)
    {
        if (SetRequest.Check(request.Items, request.Reason) is { } problem)
        {
            return SetRefused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}", []);
        }

        var refused = await AccessAsync(asker, request.Exposure, cancellationToken).ConfigureAwait(false);

        if (refused.Access is not { } sight)
        {
            return ForSet(refused.Refusal!, []);
        }

        if (request.Items.Count > sight.MostTogether)
        {
            return SetRefused(AuditMethod.InvalidRequest, SetRequestRules.TooMany(request.Items.Count, sight.MostTogether), []);
        }

        List<(EntryName Entry, string Field)> asked = [];
        List<string> shown = [];

        foreach (var item in request.Items)
        {
            if (!_source.TryResolve(HolderOf(item.Entry, sight), out var name, out var failure))
            {
                if (failure != CredentialFailure.Ambiguous)
                {
                    return ForSet(failure == CredentialFailure.NotFound && WhyNoHolder(item.Entry, sight) is { } why ? Unfound.Credential(why) : Unresolved(failure), shown);
                }

                switch (_source.Seen(item.Entry, sight))
                {
                    case [var only]:
                        name = only;
                        break;
                    case []:
                        return ForSet(Unresolved(failure), shown);
                    default:
                        return SetRefused(
                            AuditMethod.InvalidRequest,
                            "more than one item answers to a path in the set; search with find and name each item by the id it gives",
                            shown);
                }
            }

            // Before it is named in a reply, so one it can't see leaves no name there.
            if (sight.Reach(name, _source.Tags(name)) == ExposureReach.None)
            {
                return ForSet(Unfound.Credential(sight.WhyUnseen(name, _source.Tags(name), item.Field)), shown);
            }

            shown.Add(EntryName.Shown(name));

            if (_source.ItemId(name) is { } id && !items.Contains(id, StringComparer.Ordinal))
            {
                items.Add(id);
            }

            if (!sight.Permits(name, _source.Tags(name), item.Field))
            {
                return ForSet(NoSuchField(sight, name, item.Field), shown);
            }

            asked.Add((name, item.Field));
        }

        if (asked.DistinctBy(field => (EntryHandle.For(field.Entry), field.Field)).Count() != asked.Count)
        {
            return SetRefused(AuditMethod.InvalidRequest, "the request's items must name each field once", shown);
        }

        if (Unlinked(sight, asked, shown) is { } unlinked)
        {
            return unlinked;
        }

        List<DecidedRule> decisions = [];

        foreach (var (entry, field) in asked)
        {
            var decided = Decide(sight, AskedFor.Read, entry, field);

            if (decided.Rule == AccessRule.Block)
            {
                var blocked = $"the set asks for the {field} of {EntryName.Shown(entry)}, and {Blocked(decided)}";
                _narrate?.Invoke($"refused a set: {blocked}");
                return SetRefused(AuditMethod.Blocked, blocked, shown) with { Decided = AuditDeciders.Of(decided) };
            }

            if (Lacking(sight, [entry], field) is { } lacking)
            {
                return SetRefused(AuditMethod.InvalidRequest, $"{sight.Told(entry, _source.Tags(entry))}: {lacking}", shown);
            }

            decisions.Add(decided);
        }

        List<string> cooldownKeys = [.. asked.Select(field => CooldownKey(field.Entry, field.Field)).Distinct(StringComparer.Ordinal)];

        // Every value of a set is asked for each time, so its card offers nothing to keep.
        var question = Question(sight, AskedFor.Read, [.. asked.Zip(decisions).SelectMany(each => KeysOf(sight, each.First.Entry, each.First.Field, each.Second))], new Requester(request.ClientName, request.ClientLabel, request.Reason)) with
        {
            // No rule releases a set, so a setting can only refuse one.
            Standing = StandingOf(sight, now => asked.FirstOrDefault(each => !CanFind(now, each.Entry, RequestSubject.OfField(each.Field))) is { Entry: { } gone } lost
                ? Standing.Refused(now.WhyUnseen(gone, _source.Tags(gone), lost.Field))
                : Standing.Of([.. asked.Select(each => Decide(now, AskedFor.Read, each.Entry, each.Field))], mayGoThrough: false)),
            CanGoThrough = false,
            DecidedBy = AgentQuestion.SettingsOf(decisions),
        };
        var client = question.Ask.Agent;

        if (allowed is not null && allowed.Question.IsSame(question))
        {
            return Withdrawn(shown[0], cancellationToken) is { } withdrawn ? ForSet(withdrawn, shown) : Released(asked, decisions, cooldownKeys, shown, client) with { Stops = () => question.Standing().Stops };
        }

        if (cooldownKeys.Any(_gate.IsInCooldown))
        {
            var why = _gate.RefusedLately(cooldownKeys);
            _narrate?.Invoke($"refused a set: {why}");
            return SetRefused(AuditMethod.Cooldown, why, shown);
        }

        var answer = await _gate.AskAsync(cooldownKeys, question, cancellationToken, asker.Key).ConfigureAwait(false);

        if (answer.Answer == ApprovalAnswer.SettingsChanged)
        {
            return await DecideSetAsync(request, asker, items, allowed: null, cancellationToken).ConfigureAwait(false);
        }

        if (!answer.Allows)
        {
            var why = Explain(answer.Answer, cooldownKeys);
            _narrate?.Invoke($"refused a set of {asked.Count} fields for {client}: {why}");
            return SetRefused(answer.Answer.ToAuditMethod(), why, shown);
        }

        // From the start again, by the rules and the vault as they are now.
        return await DecideSetAsync(request, asker, items, new PersonsYes(question, answer), cancellationToken).ConfigureAwait(false);
    }

    // A bridge that was told no names, or not all, can't say which item holds a project's key, and names the key itself.
    private string HolderOf(string entry, AgentAccess sight) => Holders(entry, sight) is [var only] ? EntryHandle.For(only.Name) : entry;

    // Why a project's key has no holder the agent sees, for the person's log alone; null where nothing holds it.
    private LoggedAs? WhyNoHolder(string entry, AgentAccess sight) =>
        Holders(entry, _all).FirstOrDefault() is { } hidden && KpReferences.TryParse(entry, out var parsed, out _) && parsed is EnvReference key ? sight.WhyUnseen(hidden.Name, hidden.Tags, key.Key) : null;

    private List<ListedEntry> Holders(string entry, IAgentSight sight) =>
        KpReferences.TryParse(entry, out var parsed, out _) && parsed is EnvReference key && _lister.TryList(sight, out var names, out _)
            ? [.. names.Where(each => AccessIndex.KeysOf(each).Any(held => (held.Project, held.Profile, held.Key) == (key.Project, key.Profile, key.Key)))]
            : [];

    private static readonly EntryExposure _all = EntryExposure.TryCreate(["**"], out var all, out var error) ? all : throw new InvalidOperationException(error);

    /// <summary>An item's reference with its name where a bridge that wasn't told it gives the item's handle, for the vault to resolve; any other as it is.</summary>
    /// <param name="reference">The reference.</param>
    internal KpReference? Located(KpReference? reference) =>
        reference is EntryReference { Entry: { GroupPath: "", Title: var handle } } named && EntryHandle.LooksLikeHandle(handle) && _source.TryResolve(handle, out var name, out _)
            ? named with { Entry = new EntryName(name.GroupPath, name.Title) }
            : reference;

    /// <summary>
    /// Refuses a set naming an item that is neither its anchor nor one a search that found the anchor links to it, among the items the
    /// exposure admits and under the Settings that decide what a search shows; null when every item is one of those.
    /// </summary>
    private SetReply? Unlinked(AgentAccess sight, List<(EntryName Entry, string Field)> asked, List<string> shown)
    {
        if (!_lister.TryIndex(sight, Shown(sight), out var index, out var failure))
        {
            return IsStale(failure)
                ? SetRefused(AuditMethod.VaultChanged, Stale(failure, "a set"), shown)
                : SetRefused(failure == CredentialFailure.VaultLocked ? AuditMethod.VaultLocked : AuditMethod.Failed, Explain(failure), shown);
        }

        var anchor = asked[0].Entry;
        var admitted = AccessIndex.Admitted(index, sight);

        if (admitted.FirstOrDefault(entry => entry.Listing.Name.IsSameItem(anchor)) is not { } indexed)
        {
            return ForSet(Unfound.Credential(sight.WhyUnseen(anchor, _source.Tags(anchor), asked[0].Field)), shown);
        }

        var links = AccessIndex.LinksOf(indexed, admitted);

        foreach (var (entry, _) in asked)
        {
            if (!entry.IsSameItem(anchor) && !links.Any(link => link.Name.IsSameItem(entry)))
            {
                var reason = $"{sight.Told(entry, _source.Tags(entry))} is not linked to {sight.Told(anchor, _source.Tags(anchor))}, the set's first item, as find links items";
                _narrate?.Invoke($"refused a set: {reason}");
                return SetRefused(AuditMethod.InvalidRequest, reason, shown);
            }
        }

        return null;
    }

    /// <summary>Reads every field once the person allowed the set, refusing the whole set if any one cannot be read or the reply cannot carry them all.</summary>
    private SetReply Released(List<(EntryName Entry, string Field)> asked, List<DecidedRule> decisions, List<string> cooldownKeys, List<string> shown, string client)
    {
        List<ReleasedField> read = [];

        try
        {
            List<SetField> fields = [];

            for (var index = 0; index < asked.Count; index++)
            {
                var (entry, field) = asked[index];
                var key = CooldownKey(entry, field);

                if (Retyped(entry, field, decisions[index], shown[index]) is { } retyped)
                {
                    return ForSet(retyped, shown);
                }

                if (!_source.TryRead(entry, field, decisions[index].Release, out var released, out var failure, out var unfilled))
                {
                    return ForSet(Unread(failure, key, field, unfilled, shown[index], client), shown);
                }

                read.Add(released);
                fields.Add(new SetField
                {
                    Entry = shown[index],
                    Field = field,
                    Value = released.Value.ToString(),
                    CodeSeconds = released.CurrentFor is { } current ? WholeSeconds(current) : 0,
                    Item = _source.ItemId(entry),
                    Typed = decisions[index].Named,
                });
            }

            var reply = new SetReply
            {
                Decision = AuditDecision.Granted,
                Method = AuditMethod.Prompt,
                Reason = "a person approved this one set",
                Fields = fields,
                Entries = shown,
            };

            if (!ApproverProtocol.Fits(reply))
            {
                _narrate?.Invoke($"could not deliver a set of {asked.Count} fields: the reply is larger than one message");

                // The size belongs to the items, so asking again ends the same way (T-11).
                foreach (var key in cooldownKeys)
                {
                    _gate.CoolDown(key);
                }

                return SetRefused(AuditMethod.Undeliverable, ApproverProtocol.UndeliverableReason(AuditMethod.Prompt), shown);
            }

            _narrate?.Invoke($"released a set of {asked.Count} fields ({string.Join(", ", fields.Select(field => $"{field.Entry} {field.Field}"))}) to {client} once");
            return reply;
        }
        finally
        {
            foreach (var released in read)
            {
                released.Dispose();
            }
        }
    }

    private static SetReply ForSet(CredentialReply refused, IReadOnlyList<string> shown) =>
        SetRefused(refused.Method, refused.Reason, shown) with { Logged = refused.Logged };

    private static SetReply SetRefused(AuditMethod method, string reason, IReadOnlyList<string> shown) => new()
    {
        Decision = AuditDecision.Denied,
        Method = method,
        Reason = reason,
        Entries = [.. shown],
    };
}
