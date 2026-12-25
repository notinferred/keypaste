namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>A line under an uninstall's table.</summary>
/// <param name="Text">The line.</param>
/// <param name="Rest">What it counts without naming, or null.</param>
internal sealed record RemovalLine(string Text, string? Rest = null);
