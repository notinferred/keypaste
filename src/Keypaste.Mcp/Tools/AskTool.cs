using Keypaste.Core.Audit;
using Keypaste.Messages.Requests;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp.Tools;

/// <summary>The tool an agent asks for values with: one key, one field or attachment, or several together on one card.</summary>
internal sealed class AskTool(ServerOptions options, BridgeVaults vaults, AuditLog audit, HandOvers handOvers) : RequestTool(options, vaults, audit, handOvers)
{
    /// <summary>The argument that names what is asked for.</summary>
    internal const string Ids = "ids";

    private readonly BridgeVaults _vaults = vaults;

    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToolText.AskToolName,
        Title = "Ask to read values",
        Description = ToolText.AskDescription,
        InputSchema = ToolSchemas.Ask(vaults.Several),
        Annotations = Asks,
    };

    /// <inheritdoc/>
    protected override AgentRequest Read(ToolArguments arguments, Asker asker)
    {
        var ids = arguments.Texts(Ids) ?? [];
        var reason = arguments.Text("reason") ?? string.Empty;

        if (ids.Count is 0 or > SetRequestRules.MaximumFields)
        {
            return new UnreadableAsk(asker, ids, $"takes 1 to {SetRequestRules.MaximumFields} ids", reason);
        }

        List<KeyAddress> addresses = [];

        foreach (var id in ids)
        {
            if (!KeyAddress.TryRead(id, out var address, out var rule))
            {
                return new UnreadableAsk(asker, ids, rule, reason);
            }

            addresses.Add(address);
        }

        return addresses is not [var only] ? new SetAsk(asker, addresses, reason)
            : only.Key is { } key ? new KeyAsk(asker, only, key, _vaults, reason)
            : new FieldAsk(asker, only, reason);
    }
}
