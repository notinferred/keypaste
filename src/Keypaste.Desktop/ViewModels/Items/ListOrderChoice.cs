namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One row of the list header's menu: a heading, a way to group or a sort, the one in force marked.</summary>
/// <param name="Name">What it says.</param>
/// <param name="Spoken">What a screen reader says, which names its state.</param>
/// <param name="Mark">The icon of the choice in force, or null.</param>
/// <param name="Command">What choosing it does, or null for a heading.</param>
/// <param name="Parameter">What the command is given.</param>
internal sealed record ListOrderChoice(string Name, string Spoken, string? Mark, System.Windows.Input.ICommand? Command, object? Parameter)
{
    /// <summary>A line between the menu's groups, which a menu draws for a row named "-".</summary>
    internal static ListOrderChoice Line { get; } = new("-", string.Empty, null, null, null);

    internal bool IsChosen => Mark == "check";

    internal bool IsChoice => Command is not null;

    /// <summary>Whether it is where the chosen items already are, which a choice of place checks.</summary>
    internal bool IsCurrent { get; init; }

    /// <summary>How many items a folder holds, as the sidebar counts it beside the same folder; none for an empty one and for any other row.</summary>
    internal string Count { get; init; } = string.Empty;

    internal bool ShowsCount => Count.Length > 0 && !IsCurrent;
}
