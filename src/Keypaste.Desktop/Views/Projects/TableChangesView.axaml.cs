using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>What Save would write: each key's old and new values.</summary>
internal sealed partial class TableChangesView : UserControl
{
    public TableChangesView() => AvaloniaXamlLoader.Load(this);
}
