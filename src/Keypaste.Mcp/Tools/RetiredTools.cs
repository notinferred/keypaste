using Keypaste.Core.Audit;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// The tool names of keypaste 1.0, which are no longer listed and do nothing: a call to one never reaches the vault's owner, and is
/// answered with the tool that replaced it.
/// </summary>
internal static class RetiredTools
{
    private static readonly Dictionary<string, string> _instead = new(StringComparer.Ordinal)
    {
        [AuditTools.List] = "Call find with no arguments.",
        [AuditTools.Find] = "Call find with text or project.",
        [AuditTools.Credential] = "Call ask with ids from find and a reason.",
        ["request_attachment"] = "Call ask with ids such as k2_…#attachment/name and a reason.",
        [AuditTools.Set] = "Call ask with two to four ids from find and a reason.",
        [AuditTools.Value] = "Call ask with ids such as kp://project/environment/KEY and a reason.",
        [AuditTools.Save] = "Call save with project, environment and key, or item and field, and a reason.",
        [AuditTools.ItemChange] = "Call change with id, do and a reason.",
    };

    internal static IReadOnlyCollection<string> Names => _instead.Keys;

    /// <summary>What a call to an old name is answered with.</summary>
    internal static string Instead(string name) => $"{name} no longer exists and did nothing. {_instead[name]}";

    /// <summary>Answers a call to a tool that is not served.</summary>
    internal static ValueTask<CallToolResult> AnswerAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        var name = request.Params?.Name ?? string.Empty;

        return _instead.ContainsKey(name)
            ? ValueTask.FromResult(ToolResults.Refuse(Instead(name)))
            : throw new McpProtocolException($"Unknown tool: '{name}'", McpErrorCode.InvalidParams);
    }
}
