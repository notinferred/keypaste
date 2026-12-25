using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp.Tools;

/// <summary>The tool an agent asks the person to change an item with; only its needs-update mark is made without asking (T-57).</summary>
internal sealed class ChangeTool(ServerOptions options, BridgeVaults vaults, AuditLog audit) : RequestTool(options, vaults, audit)
{
    private static readonly Dictionary<string, string> _changes = new(StringComparer.Ordinal)
    {
        ["trash"] = ItemChangeRules.MoveToRecycleBin,
        ["expire"] = ItemChangeRules.MarkExpired,
        ["delete"] = ItemChangeRules.Delete,
        ["needs-update"] = ItemChangeRules.MarkNeedsUpdate,
        ["clear"] = ItemChangeRules.ClearNeedsUpdate,
    };

    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToolText.ChangeToolName,
        Title = "Ask to change an item",
        Description = ToolText.ChangeDescription,
        InputSchema = ToolSchemas.Change(vaults.Several),
        Annotations = new ToolAnnotations { ReadOnlyHint = false, DestructiveHint = true, IdempotentHint = false, OpenWorldHint = false },
    };

    /// <inheritdoc/>
    protected override AgentRequest Read(ToolArguments arguments, Asker asker)
    {
        var id = arguments.Text("id") ?? string.Empty;
        var change = arguments.Text("do") ?? string.Empty;

        return new ItemChangeAsk(asker, _changes.ContainsKey(change), new ItemChangeRequest
        {
            // find gives an item's fields as ids too, and a change is of the item whichever field was named.
            Entry = id.IndexOf('#', StringComparison.Ordinal) is EntryHandle.Length and var mark && EntryHandle.LooksLikeHandle(id[..mark]) ? id[..mark] : id,
            Change = _changes.GetValueOrDefault(change, change),
            Expires = arguments.Text("on") ?? string.Empty,
            Reason = arguments.Text("reason") ?? string.Empty,
            Exposure = asker.Exposure,
            ClientName = asker.Client.Name,
            ClientVersion = asker.Client.Version,
            ClientLabel = asker.Options.ClientLabel,
            Waits = asker.Waits,
        });
    }

    private sealed class ItemChangeAsk(Asker asker, bool isKnown, ItemChangeRequest asked) : AgentRequest
    {
        internal override CredentialRequestProblem? Problem =>
            !isKnown ? new("do", $"is one of {string.Join(", ", _changes.Keys)}")
            : ItemChangeRules.Check(asked, out _) is not { } problem ? null
            : problem.Argument switch
            {
                "entry" => problem with { Argument = "id" },
                "expires" => new("on", "is a day as yyyy-MM-dd, given only with expire"),
                _ => problem,
            };

        internal override IReadOnlyList<string> Items => [asked.Entry];

        // Changing an item takes a reach of the whole item, which a project tag never gives.
        internal override bool IsInView(EntryExposure exposure) =>
            EntryHandle.Classify(asked.Entry) != EntryAddressKind.Path || exposure.Reach(EntryName.Parse(asked.Entry), []) == ExposureReach.Entry;

        internal override async ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken)
        {
            var (reply, outcome, refusal) = await route.Connection.ChangeItemAsync(asked, cancellationToken).ConfigureAwait(false);

            return Unanswered(route, outcome, refusal, reply is null ? null : (reply.Recorded, reply.Session), keepsLate: true, cancellationToken)
                ?? new Verdict(reply!.Method, reply.Reason, Session: reply.Session)
                {
                    AppOwnsLine = true,
                    Answer = reply is { Decision: AuditDecision.Granted, Item: not null } ? ToolResults.Done : null,
                };
        }

        internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
            RequestRecords.ItemChange(asker.Client, asked, verdict.Decision, verdict.Method, verdict.Reason, resolved: null, item: null, verdict.Session, vaultKey);

        internal override string Refusal(Verdict verdict) =>
            verdict.Method == AuditMethod.InvalidRequest ? ToolText.ChangeRefused : base.Refusal(verdict);
    }
}
