using Keypaste.Core.Clients;

namespace Keypaste.Core.Approval;

/// <summary>What a yes ties an agent's settings to.</summary>
public enum ToolYes
{
    /// <summary>The maker that signed the program that asks.</summary>
    ToItsMaker = 0,

    /// <summary>The run that asks, since nothing says who made it: its next run asks each time.</summary>
    ToThisRun = 1,

    /// <summary>Nothing, since the system doesn't say which program asks: it goes on asking each time.</summary>
    ToNothing = 2,
}

/// <summary>What the person said when asked whether an agent is still their tool.</summary>
public enum ToolAnswer
{
    /// <summary>Nothing: the window was closed or never shown, so they are asked again later.</summary>
    Unanswered = 0,

    /// <summary>It is.</summary>
    Yes = 1,

    /// <summary>It isn't. What it was allowed ends.</summary>
    No = 2,
}

/// <summary>The one question about an agent that was connected by its name alone: is this still your tool? No request goes on before its answer.</summary>
/// <param name="Name">The agent's name, which its settings are kept under.</param>
/// <param name="Agent">What it is called on a screen.</param>
/// <param name="Maker">Who made the program that asks. It is never one another maker signed.</param>
/// <param name="Yes">What a yes ties its settings to.</param>
public sealed record ToolQuestion(string Name, string Agent, AgentMaker Maker, ToolYes Yes)
{
    /// <summary>The tool's ID in <see cref="McpClientCatalog"/>, whose own mark is drawn, or null.</summary>
    public string? Tool { get; init; }

    /// <summary>Where the program that asks is, or null when the system didn't say.</summary>
    public string? Program { get; init; }

    /// <summary>Its process number, or null.</summary>
    public int? Pid { get; init; }

    /// <summary>The folder it says it runs in, which nothing checks, or null.</summary>
    public string? Folder { get; init; }

    /// <summary>How many settings let it do something without asking, which a yes keeps and a no ends.</summary>
    public int Allows { get; init; }

    /// <summary>How many of all agents' settings let it do something without asking besides those: a yes has them count for it, and a no doesn't end them for the others.</summary>
    public int SharedAllows { get; init; }

    /// <summary>How many runs of it are connected, of which a yes that ties to a run is for the one that asks.</summary>
    public int Runs { get; init; }

    /// <summary>When it was asked.</summary>
    public DateTimeOffset At { get; init; }
}
