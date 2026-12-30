namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One thing an environment's menu offers.</summary>
/// <param name="Words">What it says.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Run">What it does, or null where this environment can't have it done.</param>
internal sealed record TableMenuChoice(string Words, string Icon, RelayCommand? Run)
{
    /// <summary>Whether it takes something away.</summary>
    internal bool IsDanger { get; init; }

    /// <summary>Whether a line sets it apart from the one over it.</summary>
    internal bool StartsGroup { get; init; }

    /// <summary>Why it and the one over it can't be done, said under it, or null.</summary>
    internal string? Why { get; init; }
}
