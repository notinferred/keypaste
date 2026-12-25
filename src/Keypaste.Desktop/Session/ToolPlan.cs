namespace Keypaste.Desktop.Session;

/// <summary>Everything adding keypaste to one tool would change, shown and copied before it is run. What runs is made of the same steps.</summary>
/// <param name="Lines">The command that adds it, or the lines that go into <paramref name="File"/>.</param>
/// <param name="File">The file the lines go into, or null for a command.</param>
/// <param name="RunAsync">Does it. True also stops the tool's own question, where <see cref="OwnQuestion"/> is offered.</param>
internal sealed record ToolPlan(string Lines, string? File, Func<bool, Task<ToolSetUp>> RunAsync)
{
    /// <summary>What else changes, which only keypaste can do; empty for nothing.</summary>
    internal string Also { get; init; } = string.Empty;

    /// <summary>Why the lines can't be copied, or null where they can.</summary>
    internal string? CopyProblem { get; init; }

    /// <summary>What to paste into the tool so that it adds keypaste itself, or null where it can't.</summary>
    internal string? Prompt { get; init; }

    /// <summary>What to do once it is added, such as <c>start a new Claude Code session</c>, or null for nothing.</summary>
    internal string? Next { get; init; }

    /// <summary>The offer to stop the tool's own question, or null where that isn't offered.</summary>
    internal ToolQuestion? OwnQuestion { get; init; }
}

/// <summary>The offer to stop a tool's own question before it finds or asks through keypaste.</summary>
/// <param name="Words">What it means, in words for the person.</param>
/// <param name="Changes">What is written for it.</param>
internal sealed record ToolQuestion(string Words, string Changes);

/// <summary>How adding keypaste to a tool went.</summary>
/// <param name="Problem">Why it isn't added, in words for the person, or null once it is.</param>
/// <param name="QuestionLeft">Why the tool's own question was left as it was although keypaste is added, or null.</param>
internal sealed record ToolSetUp(string? Problem, string? QuestionLeft = null);
