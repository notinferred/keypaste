using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Views.Items;

/// <summary>
/// The Trash screen.
/// </summary>
/// <remarks>
/// The chosen item's hidden values are drawn by <see cref="RevealedValue"/>, as the item pane draws them.
/// </remarks>
internal sealed partial class TrashView : UserControl
{
    public TrashView()
    {
        AvaloniaXamlLoader.Load(this);

        this.FindControl<ListDetail>("Split")!.CarryKeyboardTo(this.FindControl<Button>("BackToList")!, this.FindControl<ListBox>("TrashRows")!);
    }
}
