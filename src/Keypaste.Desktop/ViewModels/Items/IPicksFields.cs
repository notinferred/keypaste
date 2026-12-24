using System.Windows.Input;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Offers other items' fields to link to, whose rows and note one view draws wherever a link is made.</summary>
internal interface IPicksFields
{
    /// <summary>The fields offered for what was searched.</summary>
    IReadOnlyList<FieldPick> PickOptions { get; }

    /// <summary>Links to the <see cref="FieldPick"/> given.</summary>
    ICommand ChoosePickCommand { get; }
}
