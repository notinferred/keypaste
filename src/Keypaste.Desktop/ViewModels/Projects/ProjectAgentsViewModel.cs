using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What agents can read of a project in each environment, and which .env files they can read whatever that says.</summary>
internal sealed partial class ProjectAgentsViewModel : ObservableObject
{
    private readonly IProjectAgents _agents;
    private readonly ProjectTableViewModel _table;
    private readonly ProjectFilesViewModel _files;

    internal ProjectAgentsViewModel(IProjectAgents agents, ProjectTableViewModel table, ProjectFilesViewModel files)
    {
        _agents = agents;
        _table = table;
        _files = files;
    }

    [ObservableProperty]
    internal partial IReadOnlyList<string> Environments { get; private set; } = [];

    [ObservableProperty]
    internal partial IReadOnlyList<ProjectAgentRow> Rows { get; private set; } = [];

    /// <summary>A line for each folder whose .env agents can read without asking.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Files { get; private set; } = [];

    internal string MachineWords => ProjectFilesViewModel.WordsWith(_table.Environments);

    /// <summary>Reads the page again, as it opens.</summary>
    internal void Read()
    {
        Environments = [.. _table.Environments.Select(ProjectFilesViewModel.Shown)];
        Rows = [.. _agents.Read(_table.Project, _table.Environments).Select(reading =>
        {
            var name = reading.Agent is { } agent ? ProjectFilesViewModel.Shown(agent) : Strings.AllAgents;
            return new ProjectAgentRow(name, reading.Agent is null ? "users" : "bot", [.. reading.Answers.Select((answer, at) => new ProjectAgentColumn(
                Environments[at],
                WordsOf(answer),
                answer is AgentAnswer.AsksOnce or AgentAnswer.AsksEachTime,
                answer == AgentAnswer.Blocked,
                answer == AgentAnswer.Same,
                UseText.CellIs(name, Environments[at], [WordsOf(answer)])))]);
        })];
        Files = [.. _files.Folders.Where(folder => folder is { KeepsFile: true, Environment.Length: > 0 }).Select(folder => UseText.AgentsCanReadFile(ShownPath.Of(folder.Path), ProjectFilesViewModel.Shown(folder.Environment)))];
        OnPropertyChanged(nameof(MachineWords));
    }

    private static string WordsOf(AgentAnswer answer) => answer switch
    {
        AgentAnswer.AsksOnce => Strings.AsksOnce,
        AgentAnswer.AsksEachTime => Strings.AsksEachTime,
        AgentAnswer.Allowed => Strings.WithoutAsking,
        AgentAnswer.Blocked => Strings.NeverGiven,
        _ => Strings.SameAnswer,
    };
}
