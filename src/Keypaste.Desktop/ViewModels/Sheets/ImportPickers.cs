namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>The import sheet's two pickers.</summary>
/// <param name="Import">A KeePass database or an export.</param>
/// <param name="DotEnv">A <c>.env</c>, or on macOS a folder holding some.</param>
internal sealed record ImportPickers(Func<Task<string?>> Import, Func<Task<string?>> DotEnv);
