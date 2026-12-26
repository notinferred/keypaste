namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What an environment's menu offers beside showing and hiding it.</summary>
/// <param name="Words">What it says.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Run">What it does.</param>
/// <param name="IsDanger">Whether it takes something away.</param>
/// <param name="StartsGroup">Whether a line sets it apart from the one over it.</param>
internal sealed record TableMenuChoice(string Words, string Icon, RelayCommand Run, bool IsDanger = false, bool StartsGroup = false);
