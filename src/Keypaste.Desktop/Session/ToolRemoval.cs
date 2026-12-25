namespace Keypaste.Desktop.Session;

/// <summary>Everything taking keypaste out of one tool would change, shown before it is run. What runs is made of the same steps.</summary>
/// <param name="Command">The tool's own command that does it, or null where keypaste is in a settings file.</param>
/// <param name="Files">What leaves which files.</param>
/// <param name="RunAsync">Does it, and gives why keypaste is still there, in words for the person, or null once it isn't.</param>
internal sealed record ToolRemoval(string? Command, IReadOnlyList<RemovedLines> Files, Func<Task<string?>> RunAsync)
{
    /// <summary>Whether the command does the same when a person pastes it.</summary>
    internal bool CanCopy { get; init; } = true;
}

/// <summary>Lines that leave a file.</summary>
/// <param name="File">The file, as it is shown.</param>
/// <param name="Lines">The lines.</param>
internal sealed record RemovedLines(string File, string Lines);
