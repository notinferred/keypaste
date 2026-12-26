namespace Keypaste.Desktop.Session;

/// <summary>Everything adding keypaste to one tool would change, shown and copied before it is run. What runs is made of the same steps.</summary>
/// <param name="Lines">The command that adds it, or the lines that go into <paramref name="File"/>, as they are copied.</param>
/// <param name="File">The file the lines go into, or null for a command, or for lines of a tool whose file keypaste doesn't know.</param>
/// <param name="RunAsync">Does it, and gives why it isn't added, in words for the person, or null once it is. For a tool keypaste doesn't know it does only what comes before its person adds the lines: it makes <see cref="Link"/>.</param>
internal sealed record ToolPlan(string Lines, string? File, Func<Task<string?>> RunAsync)
{
    /// <summary>Checks that the tool reaches keypaste once it is added, and gives null or why it doesn't.</summary>
    internal Func<Task<string?>> CheckAsync { get; init; } = () => Task.FromResult<string?>(null);

    /// <summary><see cref="Lines"/> as they are shown, a command broken over lines.</summary>
    internal string Shown { get; init; } = Lines;

    /// <summary>The link keypaste makes first, which the command starts, or null for none.</summary>
    internal string? Link { get; init; }

    /// <summary>What else changes, which only keypaste can do; empty for nothing.</summary>
    internal string Also { get; init; } = string.Empty;

    /// <summary>Whether the lines do the same when a person pastes them.</summary>
    internal bool CanCopy { get; init; } = true;

    /// <summary>What to paste into the tool so that it adds keypaste itself, or null where it can't.</summary>
    internal string? Prompt { get; init; }

    /// <summary>What to do once it is added, such as <c>start a new Claude Code session</c>, or null for nothing.</summary>
    internal string? Next { get; init; }
}
