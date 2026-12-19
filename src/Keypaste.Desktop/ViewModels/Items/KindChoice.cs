using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One row of the list header's All kinds menu: a kind the list can narrow to, or every kind.</summary>
/// <param name="Kind">The kind, or <see cref="ItemPlace.All"/> for every kind.</param>
/// <param name="IsChosen">Whether the list is narrowed to it now.</param>
/// <param name="Command">What choosing it does.</param>
/// <param name="IsLine">Whether it is the line between All kinds and the kinds, which a menu draws for a row titled "-".</param>
internal sealed record KindChoice(ItemPlace Kind, bool IsChosen, System.Windows.Input.ICommand? Command, bool IsLine = false)
{
    /// <summary>The line under All kinds (final 412).</summary>
    internal static KindChoice Line { get; } = new(ItemPlace.All, false, null, IsLine: true);

    internal string Title => IsLine ? "-" : Kind == ItemPlace.All ? Strings.AllKinds : ItemPlaces.Title(Kind);

    /// <summary>What a screen reader says of its state: chosen, or nothing.</summary>
    internal string? Status => IsChosen ? Strings.Chosen : null;

    internal string Icon => Kind == ItemPlace.All ? "layers" : ItemPlaces.Icon(Kind);
}
