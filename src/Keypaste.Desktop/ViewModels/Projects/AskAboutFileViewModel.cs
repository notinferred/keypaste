namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Something keypaste asks about a folder's .env before it writes there again, with why and what each answer does.</summary>
/// <param name="question">The question, naming the folder.</param>
/// <param name="lines">Why it is asked, a line each.</param>
/// <param name="machineWords">What is set in monospace.</param>
/// <param name="answers">The answers, the one offered first at the end.</param>
/// <param name="close">Closes the question.</param>
internal sealed class AskAboutFileViewModel(string question, IReadOnlyList<string> lines, string machineWords, IReadOnlyList<FileAnswer> answers, Action close)
{
    internal string Question { get; } = question;

    internal IReadOnlyList<ProjectFolderNote> Lines { get; } = [.. lines.Select(line => new ProjectFolderNote(line, machineWords))];

    internal string MachineWords { get; } = machineWords;

    internal IReadOnlyList<FileAnswer> Answers { get; } = answers;

    /// <summary>What may read the file, one chosen, or none where that isn't asked.</summary>
    internal IReadOnlyList<EnvironmentChoice> Readers { get; init; } = [];

    internal bool AsksForReader => Readers.Count > 0;

    /// <summary>Leaves it for later.</summary>
    internal IRelayCommand Cancel { get; } = SheetCancel.Of(close, [.. answers.Select(answer => answer.Give)]);
}
