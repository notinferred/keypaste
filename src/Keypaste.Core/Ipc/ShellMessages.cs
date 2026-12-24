namespace Keypaste.Core.Ipc;

/// <summary>An interactive shell keypaste's hook loads a project's stage into.</summary>
public enum ShellKind
{
    /// <summary>Not a shell this version knows; never loaded.</summary>
    Unknown = 0,

    /// <summary>zsh.</summary>
    Zsh = 1,

    /// <summary>bash, Git Bash's included.</summary>
    Bash = 2,

    /// <summary>fish.</summary>
    Fish = 3,

    /// <summary>PowerShell 7 (<c>pwsh</c>) or Windows PowerShell 5.1 (<c>powershell</c>).</summary>
    PowerShell = 4,
}

/// <summary>What a shell kind is called on the wire, and the programs that run it.</summary>
public static class ShellKinds
{
    /// <summary>The word a frame names a shell kind by.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>Its word, or <c>unknown</c>.</returns>
    public static string Wire(this ShellKind kind) => kind switch
    {
        ShellKind.Zsh => "zsh",
        ShellKind.Bash => "bash",
        ShellKind.Fish => "fish",
        ShellKind.PowerShell => "powershell",
        _ => "unknown",
    };

    /// <summary>The kind a frame's word names.</summary>
    /// <param name="word">The word.</param>
    /// <returns>The kind, or <see cref="ShellKind.Unknown"/> for any other word.</returns>
    public static ShellKind Parse(string? word) => word switch
    {
        "zsh" => ShellKind.Zsh,
        "bash" => ShellKind.Bash,
        "fish" => ShellKind.Fish,
        "powershell" => ShellKind.PowerShell,
        _ => ShellKind.Unknown,
    };

    /// <summary>Whether <paramref name="program"/>, a file name without <c>.exe</c>, runs shells of <paramref name="kind"/>.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="program">The program's file name.</param>
    /// <returns><see langword="true"/> for the kind's own programs only.</returns>
    public static bool RunsAs(this ShellKind kind, string program) => kind switch
    {
        ShellKind.Zsh => string.Equals(program, "zsh", StringComparison.OrdinalIgnoreCase),
        ShellKind.Bash => string.Equals(program, "bash", StringComparison.OrdinalIgnoreCase),
        ShellKind.Fish => string.Equals(program, "fish", StringComparison.OrdinalIgnoreCase),
        ShellKind.PowerShell => string.Equals(program, "pwsh", StringComparison.OrdinalIgnoreCase)
            || string.Equals(program, "powershell", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}

/// <summary>
/// Asks the owner to load one stage of a project into the interactive shell that started the asking <c>keypaste</c>,
/// under a grant the person gives that shell until the vault locks.
/// </summary>
/// <remarks>
/// <para>
/// The shell is named by its process id, which the owner checks against the processes it reads above the connection:
/// the shell must be the asking <c>keypaste</c>'s parent, or be reached from it only through subshells of the same program,
/// and on Linux and macOS it must have a terminal. The owner binds the grant to the shell's id, start time and terminal as it
/// reads them, never as this request says them.
/// </para>
/// <para>
/// The same request, sent as <see cref="ApproverProtocol.EncodeAlive"/> encodes it, asks only whether the shell's grant
/// still stands, which releases nothing and is not recorded.
/// </para>
/// </remarks>
/// <param name="Project">The project whose stage is asked for.</param>
/// <param name="Stage">The stage, such as <c>dev</c>.</param>
/// <param name="Directory">The folder the shell is in, which the person is shown.</param>
/// <param name="Shell">The kind of shell asking.</param>
/// <param name="ShellPid">The shell's process id, its <c>$$</c> or <c>$PID</c>.</param>
public sealed record ShellLoadRequest(string Project, string Stage, string Directory, ShellKind Shell, int ShellPid)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>The shell's start time as <see cref="ShellProcesses.StartOf"/> reads it, or null; when given, the shell the owner finds must have started then.</summary>
    public long? ShellStart { get; init; }

    /// <summary>What a reference file makes of the set, as the hook claims it: <c>NAME ← KEY</c> and literal <c>NAME=value</c> lines; null outside reference-file mode.</summary>
    public IReadOnlyList<string>? FileLines { get; init; }

    /// <summary>The folder holding the <c>.env.keypaste</c> whose bytes <see cref="SealedFile"/> carries, which the person allows; null outside a folder's file.</summary>
    public string? Folder { get; init; }

    /// <summary>The folder's <c>.env.keypaste</c> exactly as read, which the owner verifies and resolves from; null outside a folder's file.</summary>
    public byte[]? SealedFile { get; init; }
}

/// <summary>Whether a shell's grant still stands.</summary>
/// <param name="Alive">Whether the shell named holds a grant for the project, stage and folder under the live unlock.</param>
/// <param name="Reason">keypaste's own words for a grant that does not stand, or empty.</param>
public sealed record ShellAliveReply(bool Alive, string Reason)
{
    /// <summary>Whether a load would be refused now, unasked: the vault differs from its file or a card is up. False from a keypaste that doesn't say.</summary>
    public bool Held { get; init; }

    /// <summary>Whether the stage's values are no longer those this shell loaded, so loading it again brings the new ones. False from a keypaste that doesn't say.</summary>
    public bool Changed { get; init; }
}

/// <summary>Reads what a shell's hook says about the shell it runs in.</summary>
public static class ShellProcesses
{
    /// <summary>When the process <paramref name="pid"/> started, in the units <see cref="ShellLoadRequest.ShellStart"/> takes.</summary>
    /// <param name="pid">The process.</param>
    /// <returns>Its start time, or null when it is gone or cannot be read.</returns>
    public static long? StartOf(int pid) => SystemProcessTree.Instance.Of(pid)?.Started;
}
