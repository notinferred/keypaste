using Keypaste.Core.Audit;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// A tool that asks the person for something: it checks the request, forwards it to
/// the vault's owner, and answers the agent (docs/security-model.md law 2).
/// </summary>
/// <remarks>
/// <b>Log first, answer second, always, and once.</b> The owner records every request it answers and says so in its reply. This class
/// records the rest before the result is returned: a call refused before it was understood, one nothing answered, one abandoned, and
/// one whose reply says it was not recorded, which is refused whatever it carried. If the log refuses, so does the call (law 3, T-6).
/// </remarks>
internal abstract class RequestTool(ServerOptions options, BridgeVaults vaults, AuditLog audit, HandOvers? handOvers = null) : McpServerTool
{
    /// <inheritdoc/>
    public override IReadOnlyList<object> Metadata => [];

    /// <summary>
    /// Keep both hints false because a client may treat either as permission to act without asking.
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

        var arguments = new ToolArguments(request);
        var (initialized, client, declared) = await McpAudit.CallerAsync(request, options, cancellationToken).ConfigureAwait(false);
        McpAudit.Calling = declared;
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
            verdict = Verdict.Invalid(malformed, arguments.Problem("is not the type the tool's schema gives"));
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

        if (verdict is { Answer: { } given, HandOver: { } handOver })
        {
            return handOvers is null
                ? throw new InvalidOperationException("a tool that gives values hands them over")
                : await handOvers.HoldAsync(request.JsonRpcRequest.Id, handOver, call => HandedOverAsync(handOver, given, verdict, asked, asker, call), cancellationToken).ConfigureAwait(false);
        }

        return Said(verdict, asked, asker);
    }

    /// <summary>The value once the owner says it may still be given; otherwise why not, on the owner's line or on this bridge's when it has none.</summary>
    private async Task<CallToolResult> HandedOverAsync(HandOver handOver, CallToolResult given, Verdict verdict, AgentRequest asked, Asker asker, CancellationToken call)
    {
        var said = await handOver.AskAsync(call).ConfigureAwait(false);

        return said is { Allowed: true } ? given : Said(
            verdict with
            {
                Answer = null,
                HandOver = null,
                Method = said?.Method ?? AuditMethod.NoSession,
                Reason = said is { Reason.Length: > 0 } ? said.Reason : "the agent wasn't given the value, since the app gave no last yes to it",
                AppOwnsLine = said is { Recorded: true },
            },
            asked,
            asker);
    }

    /// <summary>The answer or the refusal, once this bridge has written the line no owner did.</summary>
    private CallToolResult Said(Verdict verdict, AgentRequest asked, Asker asker)
    {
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

    /// <summary>The arguments, then the vault's owner, so nothing malformed ever reaches a person.</summary>
    private async ValueTask<Verdict> DecideAsync(AgentRequest asked, string vault, CancellationToken cancellationToken)
    {
        if (asked.Problem is { } problem)
        {
            return Verdict.Invalid(problem.Argument, problem.Rule);
        }

        var routing = await vaults.RouteAsync(vault, asked.Items, asked.Projects, cancellationToken).ConfigureAwait(false);

        return routing.Route is { } route
            ? await asked.SendAsync(route, cancellationToken).ConfigureAwait(false) with { Route = route }
            : new Verdict(routing.Method, routing.Reason, routing.Refusal);
    }
}
