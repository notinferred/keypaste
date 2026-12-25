namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One live session of an agent, as its detail lists it.</summary>
/// <param name="Folder">The folder it says it runs in, or a dash; display only (T-3).</param>
/// <param name="Status">When it last asked.</param>
internal sealed record AgentSession(string Folder, string Status);
