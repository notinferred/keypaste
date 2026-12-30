namespace Keypaste.Core.Approval;

/// <summary>Who a prompt says is asking: the name the requester gave itself, and the app keypaste read it in.</summary>
/// <remarks>
/// keypaste can't check the name: any process of the person's own account can start keypaste's bridge and give any name,
/// so what is decided goes by the program that was checked, <see cref="Agents.AskingAgent"/>, and never by this (THREATS.md T-3).
/// </remarks>
/// <param name="Agent">The name shown: the requester's own name, sanitized; the bridge's label is shown under Details.</param>
/// <param name="App">The app the asking program runs in, such as Terminal, read from the system when the program on the connection is keypaste's own; otherwise null.</param>
public sealed record RequesterIdentity(string Agent, string? App)
{
    /// <summary>The program on the connection and the one that started it, as the system named them, sanitized; null outside a connection.</summary>
    public string? Process { get; init; }

    /// <summary>The connected program's process id, as the system gave it; null outside a connection.</summary>
    public int? Pid { get; init; }
}
