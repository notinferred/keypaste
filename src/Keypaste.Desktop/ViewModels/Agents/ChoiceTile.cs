namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One of a few large choices shown side by side, of which one is taken.</summary>
/// <param name="icon">Its icon.</param>
/// <param name="name">What it says.</param>
/// <param name="take">Takes it.</param>
internal sealed partial class ChoiceTile(string icon, string name, Action take) : ObservableObject
{
    /// <summary>Its icon.</summary>
    internal string Icon => icon;

    /// <summary>A tool's own mark in place of the icon.</summary>
    internal string? Mark { get; init; }

    /// <summary>Whether it has a mark of its own.</summary>
    internal bool HasMark => Mark is not null;

    /// <summary>Whether it is an AI tool, whose tile is larger.</summary>
    internal bool IsTool { get; init; }

    /// <summary>What names the tiles it is one of, of which one is taken.</summary>
    internal string Group { get; init; } = "tiles";

    /// <summary>Whether it can be taken.</summary>
    [ObservableProperty]
    internal partial bool CanTake { get; set; } = true;

    /// <summary>What it says.</summary>
    internal string Name => name;

    /// <summary>A small line under it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSmall), nameof(Spoken))]
    internal partial string Small { get; set; } = string.Empty;

    /// <summary>Whether it has a small line.</summary>
    internal bool HasSmall => Small.Length > 0;

    /// <summary>Whether it is the one taken.</summary>
    [ObservableProperty]
    internal partial bool IsTaken { get; set; }

    partial void OnIsTakenChanged(bool value)
    {
        if (value)
        {
            take();
        }
    }

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => HasSmall ? $"{Name}, {Small}" : Name;
}
