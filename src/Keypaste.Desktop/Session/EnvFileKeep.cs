using Keypaste.Core.Projects;

namespace Keypaste.Desktop.Session;

/// <summary>What the person was told and chose before a .env is kept.</summary>
/// <param name="Told">What they were told Git does with it; it isn't written if Git would take it further than that.</param>
/// <param name="IgnoreInGit">Adds it to the folder's .gitignore first.</param>
internal sealed record EnvFileKeep(KeptEnvGit Told, bool IgnoreInGit = false)
{
    /// <summary>What reads the file, where they said it before.</summary>
    internal KeptEnvReader Reader { get; init; }

    /// <summary>The hash of the folder's file as an import just read it, or null.</summary>
    internal byte[]? Imported { get; init; }
}
