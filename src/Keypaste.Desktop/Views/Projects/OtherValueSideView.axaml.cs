using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One side of a key's value in the list: chosen as one of its sides, with its date and its own eye.</summary>
internal sealed partial class OtherValueSideView : UserControl
{
    public OtherValueSideView() => AvaloniaXamlLoader.Load(this);
}
