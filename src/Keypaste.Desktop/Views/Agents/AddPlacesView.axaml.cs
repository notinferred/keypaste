using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The sheet that gives projects, folders or items an answer of their own.</summary>
internal sealed partial class AddPlacesView : UserControl
{
    public AddPlacesView() => AvaloniaXamlLoader.Load(this);
}
