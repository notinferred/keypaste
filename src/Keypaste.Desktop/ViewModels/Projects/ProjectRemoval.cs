namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What the sheet asks before a project is deleted or a stage removed.</summary>
/// <param name="Question">The title, naming what goes.</param>
/// <param name="Statement">What it does, in one line, or null where the rows say it all.</param>
/// <param name="Rows">What is affected.</param>
/// <param name="Action">The button, naming what goes.</param>
/// <param name="Confirm">Does it, and answers why nothing was done, or null.</param>
internal sealed record ProjectRemoval(string Question, string? Statement, IReadOnlyList<ProjectRemovalRow> Rows, string Action, Func<Task<string?>> Confirm)
{
    internal bool HasStatement => Statement is not null;

    internal bool HasRows => Rows.Count > 0;
}
