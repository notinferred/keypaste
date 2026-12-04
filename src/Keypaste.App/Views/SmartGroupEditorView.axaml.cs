using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.App.Views;

/// <summary>The smart group editor's dialog; what it does is <see cref="ViewModels.SmartGroupEditor"/>'s.</summary>
internal sealed partial class SmartGroupEditorView : UserControl
{
    public SmartGroupEditorView() => AvaloniaXamlLoader.Load(this);
}
