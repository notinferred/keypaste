namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>One environment of a project, as a search finds it.</summary>
internal sealed record ProjectStage(ProjectRow Project, string Environment);
