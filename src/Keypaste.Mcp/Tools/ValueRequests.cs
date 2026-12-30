using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Messages.Requests;

namespace Keypaste.Mcp.Tools;

/// <summary>A request to read values, whose problems are all said of the one argument that names them.</summary>
internal abstract class ReadRequest(string reason) : AgentRequest
{
    protected string Reason { get; } = reason;

    /// <summary>The answer that gives a value once the owner says again that it may; one it can't be asked about gives nothing.</summary>
    protected static Verdict Giving(Verdict answered, HandOver? handOver, params IReadOnlyList<GivenValue> given) => handOver is null
        ? answered with { Method = AuditMethod.Failed, Reason = "the app gave a value with no way to ask about it again", AppOwnsLine = false }
        : answered with { Answer = ToolResults.Allowed(given), HandOver = handOver };

    protected static ValueTask LetGoAsync(HandOver? handOver) => handOver?.DropAsync() ?? ValueTask.CompletedTask;

    protected static CredentialRequestProblem? OfIds(CredentialRequestProblem? problem) =>
        problem is null or { Argument: "reason" } ? problem : problem with { Argument = AskTool.Ids };
}

/// <summary>Ids that name nothing askable: too many, too few, or not one keypaste gave.</summary>
internal sealed class UnreadableAsk(Asker asker, IReadOnlyList<string> ids, string rule, string reason) : ReadRequest(reason)
{
    internal override CredentialRequestProblem? Problem => new(AskTool.Ids, rule);

    internal override ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("a request with a problem is never sent");

    internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
        RequestRecords.Credential(asker.Client, string.Join(", ", ids.Take(SetRequestRules.MaximumFields)), string.Empty, Reason, verdict.Decision, verdict.Method, verdict.Reason, null, asker.Exposure, verdict.Session, vaultKey);
}

/// <summary>One field or attachment of one item.</summary>
internal sealed class FieldAsk(Asker asker, KeyAddress address, string reason) : ReadRequest(reason)
{
    internal override CredentialRequestProblem? Problem =>
        OfIds(CredentialRequestRules.Check(address.Item, address.RequestedField, address.Attachment, Reason));

    internal override IReadOnlyList<string> Items => [address.Item];

    internal override async ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken)
    {
        var exchange = await route.Connection.RequestAsync(
            new CredentialRequest
            {
                Entry = address.Item,
                Field = address.RequestedField,
                Attachment = address.Attachment,
                Reason = Reason,
                Exposure = asker.Exposure,
                ClientName = asker.Client.Name,
                ClientVersion = asker.Client.Version,
                ClientLabel = asker.Options.ClientLabel,
                Waits = asker.Waits,
            },
            cancellationToken).ConfigureAwait(false);
        var (reply, outcome, refusal) = exchange;

        if (Unanswered(route, outcome, refusal, reply is null ? null : (reply.Recorded, reply.Session), keepsLate: false, cancellationToken) is { } unanswered)
        {
            await LetGoAsync(exchange.HandOver).ConfigureAwait(false);
            return unanswered with { ResolvedEntry = reply?.Entry };
        }

        var answered = new Verdict(reply!.Method, reply.Reason, Session: reply.Session) { AppOwnsLine = true, ResolvedEntry = reply.Entry };

        return reply.Decision == AuditDecision.Granted && reply.Value is { Length: > 0 } value
            ? Giving(answered, exchange.HandOver, new GivenValue(address, value, reply.CodeSeconds))
            : answered;
    }

    internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
        RequestRecords.Credential(
            asker.Client,
            address.Item,
            address.RequestedField,
            Reason,
            verdict.Decision,
            verdict.Method,
            RequestRecords.Naming(address.Attachment, verdict.Reason),
            verdict.ResolvedEntry,
            asker.Exposure,
            verdict.Session,
            vaultKey);
}

/// <summary>The save reply omits a key entered by the person because a later read needs its own authorization.</summary>
internal sealed class KeyAsk(Asker asker, KeyAddress address, EnvReference key, BridgeVaults vaults, string reason) : ReadRequest(reason)
{
    internal override CredentialRequestProblem? Problem => OfIds(ValueRequestRules.Check(Asked));

    internal override IReadOnlyList<string> Projects => [key.Project];

    private ValueRequest Asked => new()
    {
        Project = key.Project,
        Stage = key.Profile,
        Variable = key.Key,
        VariableId = key.Id ?? string.Empty,
        Reason = Reason,
        Exposure = asker.Exposure,
        ClientName = asker.Client.Name,
        ClientVersion = asker.Client.Version,
        ClientLabel = asker.Options.ClientLabel,
        Waits = asker.Waits,
    };

    internal override async ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken)
    {
        // A mistyped name must not open a card that asks the person to type a value for it.
        if (key.Id is null)
        {
            var (near, unread) = await vaults.NearestAsync(route, key, cancellationToken).ConfigureAwait(false);

            if (unread is not null)
            {
                return unread;
            }

            if (near.Count > 0)
            {
                return new Verdict(AuditMethod.InvalidRequest, $"{key.Project}/{key.Profile} has no key of that name; the agent was given {string.Join(", ", near)}", ToolText.Nearest(key, near));
            }
        }

        var asked = Asked;
        var exchange = await route.Connection.RequestValueAsync(asked, cancellationToken).ConfigureAwait(false);
        var (reply, outcome, refusal) = exchange;

        if (Unanswered(route, outcome, refusal, reply is null ? null : (reply.Recorded, reply.Session), keepsLate: true, cancellationToken) is { } unanswered)
        {
            await LetGoAsync(exchange.HandOver).ConfigureAwait(false);
            return unanswered;
        }

        var answered = new Verdict(reply!.Method, reply.Reason, Session: reply.Session) { AppOwnsLine = true };

        if (reply is not { Outcome: ValueOutcome.Released, Value: not null })
        {
            await LetGoAsync(exchange.HandOver).ConfigureAwait(false);
        }

        return reply.Decision != AuditDecision.Granted ? answered : reply.Outcome switch
        {
            ValueOutcome.Released when reply.Value is { } value => Giving(answered, exchange.HandOver, new GivenValue(address, value, 0)),
            ValueOutcome.Saved or ValueOutcome.Reused => answered with { Answer = ToolResults.Saved(null, address.Id) },
            _ => answered with { Method = AuditMethod.Failed },
        };
    }

    internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
        RequestRecords.Value(asker.Client, Asked.Where, Asked.Named, Reason, verdict.Decision, verdict.Method, verdict.Reason, null, null, asker.Exposure, verdict.Session, vaultKey);
}

/// <summary>Several values asked for on one card, which the person allows whole or denies whole.</summary>
internal sealed class SetAsk(Asker asker, IReadOnlyList<KeyAddress> addresses, string reason) : ReadRequest(reason)
{
    // A project's key stands under its reference until the vault is chosen and says which item holds it.
    private List<SetItem> _items = [.. addresses.Select(address => new SetItem(address.Key is null ? address.Item : address.Id, address.Field))];

    internal override CredentialRequestProblem? Problem =>
        addresses.Any(address => address.Attachment is not null) ? new(AskTool.Ids, "takes an attachment by itself, with no other id")
        : OfIds(SetRequestRules.Check(_items, Reason));

    internal override IReadOnlyList<string> Items => [.. addresses.Where(address => address.Key is null).Select(address => address.Item).Distinct(StringComparer.Ordinal)];

    internal override IReadOnlyList<string> Projects => [.. addresses.Select(address => address.Key?.Project).OfType<string>().Distinct(StringComparer.Ordinal)];

    internal override async ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken)
    {
        if (addresses.Any(address => address.Key is not null))
        {
            var held = await VaultNames.HoldersAsync(route, [.. addresses.Select(address => address.Key).OfType<EnvReference>()], cancellationToken).ConfigureAwait(false);

            if (held.Refusal is { } refused)
            {
                return refused;
            }

            _items = [.. addresses.Select(address => address.Key is { } key ? new SetItem(held.Handles.GetValueOrDefault(key, address.Id), key.Key) : new SetItem(address.Item, address.Field))];
        }

        var exchange = await route.Connection.RequestSetAsync(
            new SetRequest
            {
                Items = _items,
                Reason = Reason,
                Exposure = asker.Exposure,
                ClientName = asker.Client.Name,
                ClientVersion = asker.Client.Version,
                ClientLabel = asker.Options.ClientLabel,
                Waits = asker.Waits,
            },
            cancellationToken).ConfigureAwait(false);
        var (reply, outcome, refusal) = exchange;

        if (Unanswered(route, outcome, refusal, reply is null ? null : (reply.Recorded, reply.Session), keepsLate: false, cancellationToken) is { } unanswered)
        {
            await LetGoAsync(exchange.HandOver).ConfigureAwait(false);

            // An app from before the person could allow more than the default drops such a request unread.
            return outcome == ApproverOutcome.Failed && reply is null && unanswered is { Method: AuditMethod.Failed, Refusal: null } && _items.Count > SetRequestRules.DefaultFields
                ? unanswered with { Refusal = ToolText.ManyUnanswered }
                : unanswered;
        }

        if (reply!.Decision != AuditDecision.Granted)
        {
            return new Verdict(reply.Method, reply.Reason, Session: reply.Session) { AppOwnsLine = true };
        }

        // A grant must carry exactly the fields asked, each with a value; one this bridge refuses is not the owner's line for it.
        if (reply.Fields.Count != _items.Count || reply.Fields.Any(field => field.Value.Length == 0))
        {
            await LetGoAsync(exchange.HandOver).ConfigureAwait(false);
            return new Verdict(AuditMethod.Failed, reply.Reason, Session: reply.Session);
        }

        return Giving(
            new Verdict(reply.Method, reply.Reason, Session: reply.Session) { AppOwnsLine = true },
            exchange.HandOver,
            [.. reply.Fields.Select((field, at) => new GivenValue(addresses[at], field.Value, field.CodeSeconds))]);
    }

    internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
        RequestRecords.SetRefused(asker.Client, null, _items, Reason, verdict.Method, verdict.Reason, [], asker.Exposure, verdict.Session, vaultKey);

    internal override string Refusal(Verdict verdict) =>
        verdict.Method == AuditMethod.OutOfScope && verdict.Reason != UnnamedRefusal.Reason ? ToolText.NotTogether : base.Refusal(verdict);
}
