namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One environment in the menu that shows and hides them.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="IsShown">Whether it has a column.</param>
/// <param name="ShowOnly">Shows it alone.</param>
/// <param name="Toggle">Shows or hides its column.</param>
internal sealed record EnvironmentToggle(string Name, bool IsShown, RelayCommand ShowOnly, RelayCommand Toggle)
{
    internal string OnlyLabel => Resources.UseText.ShowOnly(Name);

    internal string ToggleLabel => Resources.UseText.ShowEnvironment(Name);
}
