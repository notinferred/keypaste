using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What a row of an agent's settings shows.</summary>
/// <param name="Key">What tells it from the other rows.</param>
/// <param name="Name">What it is about.</param>
/// <param name="Value">Its answer.</param>
internal sealed record AgentSettingWords(string Key, IReadOnlyList<Word> Name, string Value)
{
    /// <summary>The signs before the answer.</summary>
    internal AnswerSigns Signs { get; init; } = AnswerSigns.None;

    /// <summary>Until when, after the answer.</summary>
    internal string Until { get; init; } = string.Empty;

    /// <summary>What it names and gets another answer, on a line of its own.</summary>
    internal string Except { get; init; } = string.Empty;

    /// <summary>What its menu offers.</summary>
    internal IReadOnlyList<AgentSettingChoice> Choices { get; init; } = [];

    /// <summary>Whether it is a part of the row above it.</summary>
    internal bool IsPart { get; init; }

    /// <summary>What a press does where it opens no menu: shows or hides its parts, or opens a sheet.</summary>
    internal Action? Press { get; init; }

    /// <summary>Whether its parts show; null for a row with none.</summary>
    internal bool? ShowsParts { get; init; }
}
