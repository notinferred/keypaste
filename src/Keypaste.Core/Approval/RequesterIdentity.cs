using Keypaste.Core.Ipc;

namespace Keypaste.Core.Approval;

/// <summary>Who a prompt says is asking: the name the requester gave itself, and the app keypaste read it in.</summary>
/// <remarks>
/// keypaste can't check the name: any process of the person's own account can start keypaste's bridge and give any name,
/// so the same rules apply whoever it says is asking (THREATS.md T-3).
/// </remarks>
/// <param name="Agent">The name shown: the requester's own name, sanitized; the bridge's label is shown under Details.</param>
/// <param name="App">The app the asking program runs in, such as Terminal, read from the system when the program on the connection is keypaste's own; otherwise null.</param>
public sealed record RequesterIdentity(string Agent, string? App)
{
    /// <summary>The program on the connection and the one that started it, as the system named them, sanitized; null outside a connection.</summary>
    public string? Process { get; init; }

    /// <summary>The connected program's process id, as the system gave it; null outside a connection.</summary>
    public int? Pid { get; init; }

    private const int _maximumAppLength = 40;

    private static readonly HashSet<string> _passedThrough = new(StringComparer.OrdinalIgnoreCase)
    {
        "sh", "bash", "zsh", "fish", "dash", "ksh", "tcsh", "csh", "nu", "login", "su", "sudo", "doas", "env",
        "cmd", "powershell", "pwsh", "conhost", "openconsole", "wsl", "wslhost", "tmux", "screen", "node", "bun", "deno",
        "python", "python3", "npx", "npm", "ptyxis-agent",
        "make", "gmake", "just", "task", "mise", "turbo", "pnpm", "yarn", "uv", "poetry", "ruby", "rake", "cargo", "go", "dotnet", "java", "nodemon",
        "time", "timeout", "nohup", "nice", "stdbuf", "xargs", "script", "watch",
    };

    private static readonly HashSet<string> _roots = new(StringComparer.OrdinalIgnoreCase)
    {
        "launchd", "systemd", "init", "explorer", "sshd", "services", "wininit",
    };

    private static readonly Dictionary<string, string> _appNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["windowsterminal"] = "Windows Terminal",
        ["gnome-terminal-server"] = "GNOME Terminal",
        ["konsole"] = "Konsole",
        ["ptyxis"] = "Ptyxis",
        ["xfce4-terminal"] = "Xfce Terminal",
        ["wezterm-gui"] = "WezTerm",
        ["alacritty"] = "Alacritty",
        ["code"] = "VS Code",
        ["cursor"] = "Cursor",
        ["claude"] = "Claude",
    };

    /// <summary>The requester for a prompt built while answering a connection, with what the system said of it.</summary>
    /// <param name="agent">The name to show.</param>
    /// <returns>The requester.</returns>
    internal static RequesterIdentity Current(string agent) => Of(PipeCaller.Lineage, agent);

    /// <summary>The requester as <paramref name="lineage"/> places it.</summary>
    /// <param name="lineage">What the system said of the connection, or null outside one.</param>
    /// <param name="agent">The name to show.</param>
    /// <returns>The requester, with its app only when the program on the connection is keypaste's own, whose parent is the requester.</returns>
    internal static RequesterIdentity Of(PeerLineage? lineage, string agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return new RequesterIdentity(agent, lineage is { IsKeypaste: true } ? AppOf(lineage.Ancestors) : null) { Process = lineage is null ? null : ProcessOf(lineage), Pid = lineage?.Chain is [var caller, ..] ? caller.Pid : null };
    }

    /// <summary>The connected program and the one that started it, on one line, as Details shows them.</summary>
    private static string? ProcessOf(PeerLineage lineage) => (lineage.Executable, lineage.Ancestors) switch
    {
        (null, _) => null,
        (var program, [var parent, ..]) => DisplayTextSanitizer.Sanitize($"{program}, started by {parent}", DisplayTextSanitizer.MaximumLength).Text,
        (var program, _) => DisplayTextSanitizer.Sanitize(program, DisplayTextSanitizer.MaximumLength).Text,
    };

    /// <summary>
    /// The app a program runs in: the first of its ancestors inside a macOS app bundle, or else the first above its parent
    /// that is not a shell or another program commands pass through, or null when the walk reaches the system's own.
    /// </summary>
    internal static string? AppOf(IReadOnlyList<string> ancestors)
    {
        ArgumentNullException.ThrowIfNull(ancestors);

        foreach (var ancestor in ancestors)
        {
            var path = ancestor.Replace('\\', '/');

            if (path.IndexOf(".app/", StringComparison.Ordinal) is > 0 and var end)
            {
                return Shown(path[(path.LastIndexOf('/', end, StringComparison.Ordinal) + 1)..end]);
            }
        }

        foreach (var ancestor in ancestors.Skip(1))
        {
            var name = PeerLineage.ProgramName(ancestor.Replace('\\', '/'));

            if (_roots.Contains(name))
            {
                return null;
            }

            if (!_passedThrough.Contains(name))
            {
                return Shown(_appNames.GetValueOrDefault(name, name));
            }
        }

        return null;
    }

    private static string? Shown(string name) =>
        EntryNameSanitizer.Sanitize(name, _maximumAppLength).Text is { Length: > 0 } text ? text : null;
}
