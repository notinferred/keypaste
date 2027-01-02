using Keypaste.Access;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What a row of an agent's settings shows.</summary>
/// <param name="Key">What tells it from the other rows.</param>
/// <param name="Name">What it is about.</param>
/// <param name="Value">Its answer.</param>
internal sealed record AgentSettingWords(string Key, IReadOnlyList<Word> Name, string Value)
{
    /// <summary>The icon before its name, or null for none.</summary>
    internal string? Icon { get; init; }

    /// <summary>How many levels it stands inside other rows.</summary>
    internal int Level { get; init; }

    /// <summary>The place it is in, which a screen reader says before a name that means nothing without it, such as an environment's.</summary>
    internal IReadOnlyList<Word> Inside { get; init; } = [];

    /// <summary>The signs before the answer.</summary>
    internal AnswerSigns Signs { get; init; } = AnswerSigns.None;

    /// <summary>What its answer does, in quiet words beside its name.</summary>
    internal string Beside { get; init; } = string.Empty;

    /// <summary>Until when, after the answer.</summary>
    internal string Until { get; init; } = string.Empty;

    /// <summary>What it names and gets another answer, on a line of its own.</summary>
    internal string Except { get; init; } = string.Empty;

    /// <summary>Makes what its menu offers, once the menu is opened, since that is worked out from every item; null for a row whose <see cref="Choices"/> are known.</summary>
    internal Func<IReadOnlyList<AgentSettingChoice>>? Offer { get; init; }

    /// <summary>What its menu offers.</summary>
    internal IReadOnlyList<AgentSettingChoice> Choices { get => field ??= Offer?.Invoke() ?? []; init; }

    /// <summary>Whether it opens a menu.</summary>
    internal bool HasMenu => Offer is not null || Choices.Count > 0;

    /// <summary>Whether it is a part of the row above it.</summary>
    internal bool IsPart { get; init; }

    /// <summary>What a press does where it opens no menu: shows or hides its parts, or opens a sheet.</summary>
    internal Action? Press { get; init; }

    /// <summary>Opens or closes the rows inside it, on a button of its own beside the answer's; null for a row that holds none.</summary>
    internal Action? Turn { get; init; }

    /// <summary>Whether it is marked as what decides a request the person came from.</summary>
    internal bool IsMarked { get; init; }

    /// <summary>Whether its parts or the rows inside it show; null for a row with none.</summary>
    internal bool? ShowsParts { get; init; }
}
