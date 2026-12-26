using Keypaste.Core.Projects;

namespace Keypaste.Desktop.Session;

/// <summary>What Git does with a folder's .env.</summary>
/// <param name="Git">How far Git would take the file now.</param>
/// <param name="IsInHistory">Whether Git already has it.</param>
internal readonly record struct EnvFileFacts(KeptEnvGit Git, bool IsInHistory)
{
    /// <summary>The service that copies the folder to other devices, where its path says so, or null.</summary>
    internal string? SyncedBy { get; init; }

    /// <summary>Whether Git would save the file, since nothing ignores it.</summary>
    internal bool WouldBeSaved => Git == KeptEnvGit.NotIgnored;
}
