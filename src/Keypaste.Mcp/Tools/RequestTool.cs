using Keypaste.Core.Audit;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// A tool that asks the person for something: it checks the request, checks it against what this bridge was configured to expose,
/// forwards it to the vault's owner, and answers the agent (SECURITY.md law 2).
/// </summary>
/// <remarks>
/// <b>Log first, answer second, always, and once.</b> The owner records every request it answers and says so in its reply. This class
/// records the rest before the result is returned: a call refused before it was understood, one nothing answered, one abandoned, and
/// one whose reply says it was not recorded, which is refused whatever it carried. If the log refuses, so does the call (law 3, T-6).
/// </remarks>
internal abstract class RequestTool(ServerOptions options, BridgeVaults vaults, AuditLog audit) : McpServerTool
{
    /// <inheritdoc/>
    public override IReadOnlyList<object> Metadata => [];

    /// <summary>
    /// The hints of a tool a person is asked about. Read-only and idempotent are false even where nothing is written, since a client reads
    /// either as safe to run without asking its user, which is the approval law 2 exists for.
    /// </summary>
    protected static ToolAnnotations Asks { get; } = new()
    {
        ReadOnlyHint = false,
        DestructiveHint = false,
        IdempotentHint = false,
        OpenWorldHint = false,
    };

    /// <summary>The request the arguments make, whatever is wrong with it, so that its line says what was asked.</summary>
    protected abstract AgentRequest Read(ToolArguments arguments, Asker asker);

    /// <inheritdoc/>
    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var arguments = new ToolArguments(request.Params?.Arguments);
        var (initialized, client) = await McpAudit.CallerAsync(request, options, cancellationToken).ConfigureAwait(false);
        var vault = arguments.Text("vault") ?? string.Empty;
        var asker = new Asker(client, options) { Waits = arguments.Flag("wait") ?? true };
        var asked = Read(arguments, asker);

        Verdict verdict;

        if (!initialized)
        {
            verdict = new Verdict(AuditMethod.NotInitialized, "the agent called a tool before the initialize handshake completed", ToolText.NotInitialized);
        }
        else if (arguments.Malformed is { } malformed)
        {
            verdict = Verdict.Invalid(malformed, "is not the type the tool's schema gives");
        }
        else
        {
            using var heartbeat = Heartbeat.Start(request, cancellationToken);

            try
            {
                verdict = await DecideAsync(asked, vault, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                verdict = Verdict.Withdrawn;
            }
            catch (Exception)
            {
                // Denying is already the answer; the line below is what has to survive a failure nobody predicted (law 7).
                verdict = new Verdict(AuditMethod.Failed, "the request could not be completed");
            }
        }

        if (!verdict.AppOwnsLine && !audit.TryAppend(asked.Line(verdict, verdict.Route is { } route ? route.Key : vaults.SoleKey), out _))
        {
            return ToolResults.Refuse(ToolText.AuditUnavailable);
        }

        if (verdict.Answer is { } answer)
        {
            return answer;
        }

        var refusal = verdict.Refusal ?? (verdict.AwaitsPerson && !asker.Waits ? ToolText.Asked : asked.Refusal(verdict));

        return ToolResults.Denied(verdict, vaults.Several && verdict.Route?.Vault is { } named ? ToolText.InVault(named.Name, refusal) : refusal);
    }

    /// <summary>The arguments, then what this bridge exposes, then the vault's owner, so nothing malformed or out of view ever reaches a person.</summary>
    private async ValueTask<Verdict> DecideAsync(AgentRequest asked, string vault, CancellationToken cancellationToken)
    {
        if (asked.Problem is { } problem)
        {
            return Verdict.Invalid(problem.Argument, problem.Rule);
        }

        if (!asked.IsInView(options.Exposure))
        {
            return new Verdict(AuditMethod.OutOfScope, "the item is outside what this agent can see through this bridge");
        }

        var routing = await vaults.RouteAsync(vault, asked.Items, asked.Projects, cancellationToken).ConfigureAwait(false);

        return routing.Route is { } route
            ? await asked.SendAsync(route, cancellationToken).ConfigureAwait(false) with { Route = route }
            : new Verdict(routing.Method, routing.Reason, routing.Refusal);
    }
}
