using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// One item a clash card lists, as a row: its title and folder, then when the item changed, or who supplied its value; its value masked
/// at the row's end, shown only by its eye (THREATS.md T-13, T-25, T-79). No part of the value is in the row's words or its name.
/// </summary>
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

    /// <summary>The folder after the title, " · Work › Payments", or nothing for an item at the top.</summary>
    internal string PlaceWords => Place.Length > 0 ? " \u00b7 " + Place : string.Empty;

    /// <summary>The row's second line: who supplied its value when an agent did, else when the item changed.</summary>
    internal string Detail => HasOrigin ? Origin : Changed;

    /// <summary>What a screen reader says for the row: its title, its folder and its second line, never its value.</summary>
    internal string Spoken => string.Join(", ", new[] { Title, Place, Detail }.Where(part => part.Length > 0));

    /// <summary>Its value as Reveal draws it.</summary>
    internal PromptValueReveal Revealed { get; }

    /// <summary>Whether it is the one picked.</summary>
    [ObservableProperty]
    internal partial bool IsPicked { get; set; }
}
