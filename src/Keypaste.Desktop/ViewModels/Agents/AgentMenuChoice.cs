namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One row of a table row's menu on Agents, drawn by the theme's marked choice: its words, the one in force checked.</summary>
/// <param name="Name">What it says.</param>
/// <param name="Spoken">What a screen reader says, which names its state.</param>
/// <param name="Mark">The icon of the choice in force, or null.</param>
/// <param name="Command">What choosing it does.</param>
/// <param name="Parameter">What the command is given.</param>
internal sealed record AgentMenuChoice(string Name, string Spoken, string? Mark, System.Windows.Input.ICommand Command, object? Parameter)
{
    internal bool IsChoice => Command is not null;

    /// <summary>A menu row whose words say it, checked while it holds.</summary>
    internal static AgentMenuChoice Of(string words, bool chosen, System.Windows.Input.ICommand command, object? parameter) =>
        new(words, chosen ? $"{words}, chosen" : words, chosen ? "check" : null, command, parameter);
}
