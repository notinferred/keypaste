namespace Keypaste.Core.Agents;

/// <summary>One line of an agent's page: something an agent may do somewhere, the answer it gets there now, and until when.</summary>
/// <param name="Name">What it is about.</param>
/// <param name="Actions">What a change of it changes.</param>
/// <param name="Place">Where.</param>
/// <param name="Kinds">The kinds of value it names, or nothing for a row about values that needn't be named.</param>
/// <param name="For">Whose setting it is, which a change is written for.</param>
/// <param name="Answer">The answer the engine gives there.</param>
public sealed record AccessRow(IReadOnlyList<Word> Name, AccessActions Actions, AccessPlace Place, IReadOnlyList<RuledType> Kinds, Who For, AccessRule Answer)
{
    /// <summary>Whether the first Always allow in a project covers that environment's keys, so it asks once and not each time.</summary>
    public bool AsksOnce { get; init; }

    /// <summary>Whether it has no answer of its own and goes by what using the project's keys gets.</summary>
    public bool FollowsUse { get; init; }

    /// <summary>When the answer ends, or null for when the person removes it.</summary>
    public AccessEnd? End { get; init; }

    /// <summary>The agent whose run a yes to all agents ends with, or null for one that outlasts it.</summary>
    internal string? EndsWithRunOf { get; init; }

    /// <summary>Whether something is said of the very thing it is about.</summary>
    public bool IsOwn { get; init; }

    /// <summary>Whether the person gave this answer, here or for something wider, rather than keypaste.</summary>
    public bool IsGiven { get; init; }

    /// <summary>Whether the page has it whatever is said.</summary>
    public bool IsGeneral { get; init; }

    /// <summary>Whether it is about everything the agent can see, or every environment of a kind.</summary>
    internal bool IsWide { get; init; }

    /// <summary>What it is about, as the engine finds it in the open vault.</summary>
    internal IReadOnlyList<PlacedSentence> Placed { get; init; } = [];

    /// <summary>All that it names and that gets another answer, such as <c>except shopfront production</c>, or nothing.</summary>
    public string Except => SettingWords.Except(Excepted);

    /// <summary>The same, each by name.</summary>
    public IReadOnlyList<string> Excepted { get; init; } = [];

    /// <summary>What tells it from the other rows, whatever its answer is.</summary>
    public string Key => $"{Place.Vault} {Place.Project} {Place.Stage} {Place.Stages} {Place.Folder} {Place.Item} {Place.Field} {Place.Fields} {Place.Pattern} {Place.Names?.Project} {Place.InSight}|{Actions}|{string.Join(' ', Kinds.Select(kind => kind.Token))}";

    /// <summary>The answer in words.</summary>
    public string AnswerWords => FollowsUse ? "Follows the project" : AsksOnce ? "Asks once" : SettingWords.Answer(Answer);

    /// <summary>When it ends in words, or nothing where that says nothing.</summary>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <param name="runOf">The tool whose run it ends with by itself, or null for one that doesn't.</param>
    /// <returns>The words.</returns>
    public string EndWords(DateTimeOffset now, string? runOf = null) =>
        !IsGiven || FollowsUse || (End is null && Answer != AccessRule.Allow) ? string.Empty : EndWords(End, now, runOf ?? (EndsWithRunOf is { } agent ? AskWords.ToolName(agent) : null));

    /// <summary>When an answer ends in words.</summary>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <param name="runOf">The tool whose run it ends with by itself, or null for one that doesn't.</param>
    /// <returns>The words.</returns>
    public static string EndWords(AccessEnd? end, DateTimeOffset now, string? runOf = null) => end switch
    {
        null when runOf is null => "until you remove it",
        null => $"until {SettingWords.Until(end, now, runOf)}",
        { Time: null } => "until lock",
        _ => $"until {SettingWords.Until(end, now).Replace(" today", string.Empty, StringComparison.Ordinal)}",
    };
}
