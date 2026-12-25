using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Security;

/// <summary>
/// Security › Shared links: what each link carries, to whom and on what terms, and whether it
/// still opens. Links are made from an item's Share…, in <see cref="Sheets.ShareDialogView"/>.
/// </summary>
internal sealed partial class SharingView : UserControl
{
    public SharingView() => AvaloniaXamlLoader.Load(this);
}
