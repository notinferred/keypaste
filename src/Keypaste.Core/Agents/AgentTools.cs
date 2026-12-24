using Keypaste.Core.Ipc;

namespace Keypaste.Core.Agents;

/// <summary>
/// The AI tools keypaste knows by the programs they run and by the variables they set in the commands they start, so what one of them
/// starts is never taken for the person's own.
/// </summary>
/// <remarks>
/// Both are read to ask more often, never less: a tool not listed here, or one that hides both, looks like the person's own terminal
/// (THREATS.md T-30, SECURITY.md law 13).
/// </remarks>
public static class AgentTools
{
    // Compared with a program's file name and with each folder it is in, since installers name the folder and not the file: claude/versions/2.1.0.
    private static readonly HashSet<string> _programs = new(StringComparer.OrdinalIgnoreCase)
    {
        "claude", "codex", "cursor-agent", "aider", "gemini", "gemini-cli", "opencode", "copilot", "amp", "crush", "droid", "qwen", "kiro-cli",
        "claude-code", "goose", "auggie",
    };

    /// <summary>The variables AI tools set in the commands and shells they start.</summary>
    public static IReadOnlyList<string> Markers { get; } =
    [
        "CLAUDECODE", "CODEX_SANDBOX", "CODEX_SANDBOX_NETWORK_DISABLED", "CODEX_THREAD_ID", "CURSOR_AGENT", "GEMINI_CLI", "OPENCODE",
        "AUGMENT_AGENT", "CLINE_ACTIVE", "AI_AGENT",
    ];

    /// <summary>The marker an AI tool set, or null when none is.</summary>
    /// <param name="read">Reads one variable of this process.</param>
    /// <returns>The marker's name.</returns>
    public static string? MarkerIn(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);

        return Markers.FirstOrDefault(marker => !string.IsNullOrEmpty(read(marker)));
    }

    /// <summary>Whether an executable's path is a known AI tool's.</summary>
    /// <param name="executable">The path, as the system gave it.</param>
    /// <returns>True when its file, or a folder it is in, is named as a tool's.</returns>
    internal static bool Runs(string executable)
    {
        ArgumentNullException.ThrowIfNull(executable);

        var parts = executable.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        return parts.Any(part => _programs.Contains(part.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? part[..^4] : PeerLineage.ProgramName(part)));
    }
}
