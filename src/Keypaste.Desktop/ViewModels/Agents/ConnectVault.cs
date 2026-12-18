namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A vault Connect may allow the tool, and whether the person chose it.</summary>
/// <param name="path">The vault's path.</param>
/// <param name="chosen">Whether it starts chosen.</param>
internal sealed partial class ConnectVault(string path, bool chosen) : ObservableObject
{
    /// <summary>The vault's path, which the registration pins.</summary>
    internal string Path { get; } = path;

    /// <summary>The vault's name, as prompts and the bridge's results give it.</summary>
    internal string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);

    /// <summary>Whether the tool may reach it.</summary>
    [ObservableProperty]
    internal partial bool IsChosen { get; set; } = chosen;
}
