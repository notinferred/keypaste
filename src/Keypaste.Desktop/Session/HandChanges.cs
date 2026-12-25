using Keypaste.Core.Projects;

namespace Keypaste.Desktop.Session;

/// <summary>Everything changed by hand in one .env, as it was when it was asked for.</summary>
/// <param name="Edits">The keys changed; none for a file that can't be read.</param>
internal sealed record HandChanges(IReadOnlyList<HandEdit> Edits)
{
    /// <summary>The environment they were made to.</summary>
    internal string Environment { get; init; } = string.Empty;

    /// <summary>Why the file can't be read, or null.</summary>
    internal string? Unreadable { get; init; }

    /// <summary>Why they can't be taken into keypaste as they are, or null.</summary>
    internal string? Refusal { get; init; }

    /// <summary>What they are read from, which settling them is bound to.</summary>
    internal KeptEnvDifference? Shown { get; init; }
}
