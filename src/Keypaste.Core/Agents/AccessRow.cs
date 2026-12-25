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

    /// <summary>Whether the person gave this answer, rather than keypaste.</summary>
    public bool IsOwn { get; init; }

    /// <summary>What inside it gets another answer, such as <c>except shopfront production</c>, or nothing.</summary>
    public string Except { get; init; } = string.Empty;

    /// <summary>What tells it from the other rows, whatever its answer is.</summary>
    public string Key => $"{For.Kind} {For.Name}|{Place.Vault} {Place.Project} {Place.Stage} {Place.Stages} {Place.Folder} {Place.Item} {Place.Field} {Place.Pattern} {Place.InSight}|{(Actions.HasFlag(AccessActions.Use) ? AccessActions.Use : Actions)}|{string.Join(' ', Kinds.Select(kind => kind.Token))}";

    /// <summary>The answer in words.</summary>
    public string AnswerWords => FollowsUse ? "Follows the project" : AsksOnce ? "Asks once" : SettingWords.Answer(Answer);

    /// <summary>When it ends in words, or nothing where that says nothing.</summary>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <returns>The words.</returns>
    public string EndWords(DateTimeOffset now) =>
        !IsOwn || FollowsUse || (End is null && Answer != AccessRule.Allow) ? string.Empty : EndWords(End, now);

    /// <summary>When an answer ends in words.</summary>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <returns>The words.</returns>
    public static string EndWords(AccessEnd? end, DateTimeOffset now) => end switch
    {
        null => "until you remove it",
        { Time: null } => "until lock",
        _ => $"until {SettingWords.Until(end, now).Replace(" today", string.Empty, StringComparison.Ordinal)}",
    };
}
