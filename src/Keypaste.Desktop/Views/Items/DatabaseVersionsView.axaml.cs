using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Items;

/// <summary>The connections an older Database item holds, side by side, for the person to choose one.</summary>
internal sealed partial class DatabaseVersionsView : UserControl
{
    public DatabaseVersionsView() => AvaloniaXamlLoader.Load(this);
}
