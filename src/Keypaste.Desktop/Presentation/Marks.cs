using Keypaste.Core.Clients;

namespace Keypaste.Desktop.Presentation;

/// <summary>Which mark in <c>Theme/Icons/Marks.axaml</c> draws an AI tool or a service that issues keys.</summary>
internal static class Marks
{
    private static readonly Dictionary<string, string> _tools = new(StringComparer.Ordinal)
    {
        [McpClient.ClaudeCodeId] = "claude",
        ["claude-desktop"] = "claude",
        ["codex"] = "codex",
        ["cursor"] = "cursor",
        ["gemini-cli"] = "gemini",
        ["vscode"] = "copilot",
    };

    private static readonly HashSet<string> _services = new(StringComparer.OrdinalIgnoreCase) { "Cloudflare", "GitHub", "Postgres", "Resend", "Sentry", "Stripe", "Vercel" };

    /// <summary>A tool's mark by its ID in <see cref="McpClientCatalog"/>, or null for one drawn by the plain icon.</summary>
    internal static string? OfTool(string? id) => id is null ? null : _tools.GetValueOrDefault(id);

    /// <summary>A service's mark by its name, or null.</summary>
    internal static string? OfService(string? name) => name is not null && _services.TryGetValue(name, out var service) ? service.ToLowerInvariant() : null;
}
