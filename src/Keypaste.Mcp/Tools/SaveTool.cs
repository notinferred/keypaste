using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp.Tools;

/// <summary>The tool an agent asks the person to save a secret with: one they type or generate, which the agent never sees, or one the agent already holds.</summary>
internal sealed class SaveTool(ServerOptions options, BridgeVaults vaults, AuditLog audit) : RequestTool(options, vaults, audit)
{
    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToolText.SaveToolName,
        Title = "Ask to save a secret",
        Description = ToolText.SaveDescription,
        InputSchema = ToolSchemas.Save(vaults.Several),
        Annotations = Asks,
    };

    /// <inheritdoc/>
    protected override AgentRequest Read(ToolArguments arguments, Asker asker)
    {
        var project = arguments.Text("project") ?? string.Empty;

        return new SaveAsk(asker, new SaveRequest
        {
            Item = arguments.Text("item") ?? string.Empty,
            Field = arguments.Text("field") ?? string.Empty,
            Project = project,
            Environment = arguments.Text("environment") ?? (project.Length > 0 ? EnvProfileNames.Default : string.Empty),
            Key = arguments.Text("key") ?? string.Empty,
            Reason = arguments.Text("reason") ?? string.Empty,
            Value = arguments.Text("value"),
            Exposure = asker.Exposure,
            ClientName = asker.Client.Name,
            ClientVersion = asker.Client.Version,
            ClientLabel = asker.Options.ClientLabel,
            Waits = asker.Waits,
        });
    }

    private sealed class SaveAsk(Asker asker, SaveRequest asked) : AgentRequest
    {
        internal override CredentialRequestProblem? Problem => SaveRequestRules.Check(asked);

        internal override IReadOnlyList<string> Items => asked.ForProject ? [] : [asked.Item];

        internal override IReadOnlyList<string> Projects => asked.ForProject ? [asked.Project] : [];

        internal override bool IsInView(EntryExposure exposure) => asked.ForProject || exposure.MayPermit(EntryName.Parse(asked.Item), asked.Field);

        internal override async ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken)
        {
            var (reply, outcome, refusal) = await route.Connection.SaveAsync(asked, cancellationToken).ConfigureAwait(false);

            if (Unanswered(route, outcome, refusal, reply is null ? null : (reply.Recorded, reply.Session), keepsLate: true, cancellationToken) is { } unanswered)
            {
                return unanswered;
            }

            // The owner's own reference names no environment, so ask and run, which release from one, could not take it back.
            var id = asked.ForProject ? KpReferences.For(asked.Project, asked.Environment, asked.Key) : null;

            return new Verdict(reply!.Method, reply.Reason, Session: reply.Session)
            {
                AppOwnsLine = true,
                Answer = reply is { Decision: AuditDecision.Granted, Where: { } where } ? ToolResults.Saved(where, id) : null,
            };
        }

        internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
            RequestRecords.Save(asker.Client, asked, verdict.Decision, verdict.Method, verdict.Reason, verdict.Session, vaultKey);
    }
}
