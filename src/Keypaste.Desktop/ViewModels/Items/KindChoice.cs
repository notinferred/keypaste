using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One row of the list header's All kinds menu: a kind the list can narrow to, or every kind.</summary>
/// <param name="Kind">The kind, or <see cref="ItemPlace.All"/> for every kind.</param>
/// <param name="IsChosen">Whether the list is narrowed to it now.</param>
/// <param name="Command">What choosing it does.</param>
internal sealed record KindChoice(ItemPlace Kind, bool IsChosen, System.Windows.Input.ICommand Command)
{
    internal string Title => Kind == ItemPlace.All ? Strings.AllKinds : ItemPlaces.Title(Kind);

    internal string Icon => Kind == ItemPlace.All ? "layers" : ItemPlaces.Icon(Kind);
}
