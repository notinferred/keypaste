using Keypaste.Core.Clients;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The sheet that stops the question a tool asks by itself before its agent finds or asks for something, or lets it ask again: what is left then, and the lines that do it.</summary>
/// <param name="question">The question.</param>
/// <param name="tool">The tool.</param>
/// <param name="close">Closes the sheet.</param>
internal sealed partial class OwnQuestionViewModel(ToolQuestion question, AgentTool tool, Action close) : AgentSheetViewModel(UseText.OwnQuestionOf(tool.Name), close)
{
    /// <summary>Whether it is stopped now.</summary>
    internal bool IsStopped => question.IsStopped;

    /// <summary>What is left once it is stopped, or that it may ask again.</summary>
    internal string Offer { get; } = question.IsStopped ? UseText.TakeOutToAskAgain(tool.Name) : McpOwnQuestion.Offer([tool.Name]);

    /// <summary>The file it is stopped in.</summary>
    internal string File => question.File;

    /// <summary>The lines that stop it, each marked as added or, while it is stopped, as removed.</summary>
    internal string Lines { get; } = string.Join('\n', question.Lines.Split('\n').Select(line => $"{(question.IsStopped ? '-' : '+')} {line}".TrimEnd()));

    /// <summary>What the button does.</summary>
    internal string ChangeLabel => IsStopped ? Strings.AskAgain : Strings.StopIt;

    /// <summary>Stops it, or lets it ask again.</summary>
    [RelayCommand]
    private async Task ChangeAsync()
    {
        if (await TryAsync(question.ChangeAsync))
        {
            CloseCommand.Execute(null);
        }
    }
}
