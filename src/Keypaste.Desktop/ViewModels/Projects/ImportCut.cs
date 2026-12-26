using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What a key's row says where the text after a # was read as a comment, and what takes the value the other way.</summary>
/// <param name="Name">The key, fit to show.</param>
/// <param name="Words">How the value is taken now.</param>
/// <param name="Action">What the button does.</param>
/// <param name="Switch">Takes the value whole, or cut again.</param>
/// <param name="Focus">Keeps the keyboard on the button when the rows are drawn again after it was pressed, or null.</param>
internal sealed record ImportCut(string Name, string Words, string Action, IRelayCommand Switch, FocusRequest? Focus)
{
    internal string Help => $"{Name}: {Words}";
}
