using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>What a .env brings, before any of it is saved.</summary>
internal sealed partial class ImportCheckView : UserControl
{
    public ImportCheckView() => AvaloniaXamlLoader.Load(this);
}
