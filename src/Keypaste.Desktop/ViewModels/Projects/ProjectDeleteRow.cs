namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A row of what deleting a project removes: its icon, what it is and how much of it there is.</summary>
internal sealed record ProjectDeleteRow(string Icon, string Name, string Amount);
