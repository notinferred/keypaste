using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One item a clash picker lists, as a radio row: its title and place, what tells it apart, and its value masked.</summary>
internal sealed partial class ClashOptionRow : ObservableObject
{
    internal ClashOptionRow(int index, ClashOption option)
    {
        Index = index;
        Title = option.Title;
        Place = option.Place;
        Changed = option.Changed;
        Origin = option.Origin;
        Revealed = new PromptValueReveal(option.Value);
    }

    /// <summary>Its place in the prompt's list, which the answer names.</summary>
    internal int Index { get; }

    internal string Title { get; }

    internal string Place { get; }

    internal string Changed { get; }

    internal string Origin { get; }

    internal bool HasOrigin => Origin.Length > 0;

    internal bool HasChanged => Changed.Length > 0 && !HasOrigin;

    /// <summary>Its value as Reveal draws it.</summary>
    internal PromptValueReveal Revealed { get; }

    /// <summary>Whether it is the one picked.</summary>
    [ObservableProperty]
    internal partial bool IsPicked { get; set; }
}
