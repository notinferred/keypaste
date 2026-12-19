using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// One item a clash card lists, as a row: its title, and at its end where its value ends and when the item changed, or the origin an
/// agent's value records in place of the change.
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
        Ends = EndOf(option.Value.Text);
        Small = string.Join(" \u00b7 ", new[] { Ends.Length > 0 ? "ends " + Ends : string.Empty, HasOrigin ? Origin : Changed }.Where(part => part.Length > 0));
    }

    /// <summary>The fewest characters a value has before its card shows where it ends; a shorter one shows none, so no row gives away much of it.</summary>
    internal const int ShortestShownEnd = 16;

    /// <summary>How many of a value's last characters its row shows, as a card number's last four tell cards apart.</summary>
    internal const int EndLength = 4;

    /// <summary>A value's last <see cref="EndLength"/> characters after an ellipsis, or nothing for a value shorter than <see cref="ShortestShownEnd"/>.</summary>
    internal static string EndOf(string value) =>
        value.Length >= ShortestShownEnd ? string.Concat("\u2026", value.AsSpan(value.Length - EndLength)) : string.Empty;

    /// <summary>Its place in the prompt's list, which the answer names.</summary>
    internal int Index { get; }

    internal string Title { get; }

    internal string Place { get; }

    internal string Changed { get; }

    internal string Origin { get; }

    internal bool HasOrigin => Origin.Length > 0;

    internal bool HasChanged => Changed.Length > 0 && !HasOrigin;

    /// <summary>Where its value ends, such as <c>…tter</c>, or nothing.</summary>
    internal string Ends { get; }

    /// <summary>The row's quieter words at its end: where the value ends, then when the item changed or who supplied its value.</summary>
    internal string Small { get; }

    /// <summary>What a screen reader says for the row: its title and its quieter words.</summary>
    internal string Spoken => Small.Length > 0 ? $"{Title}, {Small}" : Title;

    /// <summary>Whether it is the one picked.</summary>
    [ObservableProperty]
    internal partial bool IsPicked { get; set; }
}
