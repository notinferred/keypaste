using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The sheet that stops the question a tool asks by itself before its agent finds or asks for something: what is left then, and the lines that do it.</summary>
/// <param name="question">The question.</param>
/// <param name="tool">The tool.</param>
/// <param name="close">Closes the sheet.</param>
internal sealed partial class OwnQuestionViewModel(ToolQuestion question, AgentTool tool, Action close) : AgentSheetViewModel(UseText.OwnQuestionOf(tool.Name), close)
{
    /// <summary>What is left once it is stopped.</summary>
    internal string Offer { get; } = McpOwnQuestion.Offer([tool.Name]);

    /// <summary>The file it is stopped in.</summary>
    internal string File => question.File;

    /// <summary>The lines that stop it, each marked as added.</summary>
    internal string Lines { get; } = string.Join('\n', question.Lines.Split('\n').Select(line => $"+ {line}".TrimEnd()));

    /// <summary>Stops it.</summary>
    [RelayCommand]
    private async Task StopAsync()
    {
        if (await TryAsync(question.StopAsync))
        {
            CloseCommand.Execute(null);
        }
    }
}
