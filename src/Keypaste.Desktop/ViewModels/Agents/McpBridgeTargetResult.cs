using Keypaste.Core.Clients;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The bridge a client is told to start, or why there is none.</summary>
/// <param name="Target">The bridge, or null.</param>
/// <param name="Error">Why there is none, or null.</param>
internal sealed record McpBridgeTargetResult(McpBridgeTarget? Target, string? Error)
{
    /// <summary>The bridge the desktop registers, as <see cref="McpServerLocator.TryForDesktop"/> finds it.</summary>
    /// <param name="appDirectory">The desktop's own directory.</param>
    /// <param name="appImage">The AppImage the desktop runs from, or null.</param>
    /// <param name="pathVariable">The PATH environment variable.</param>
    internal static McpBridgeTargetResult ForDesktop(string appDirectory, McpAppImage? appImage, string? pathVariable) =>
        McpServerLocator.TryForDesktop(appDirectory, appImage, pathVariable, out var target, out var error)
            ? new McpBridgeTargetResult(target, Error: null)
            : new McpBridgeTargetResult(Target: null, error);
}
