namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>Where the import sheet hands a file.</summary>
/// <param name="Import">The dialog that imports a KeePass database or an export.</param>
/// <param name="DotEnv">The named project's review of a <c>.env</c>.</param>
internal sealed record ImportDestinations(Action<string> Import, Action<string, string> DotEnv);
