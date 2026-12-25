using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Search;

/// <summary>The smart group editor's dialog; what it does is <see cref="ViewModels.Search.SmartGroupEditor"/>'s.</summary>
internal sealed partial class SmartGroupEditorView : UserControl
{
    public SmartGroupEditorView() => AvaloniaXamlLoader.Load(this);
}
