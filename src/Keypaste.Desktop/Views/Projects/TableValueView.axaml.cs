using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A value beside the table: its first line, dots for a secret, Missing, and how many lines follow.</summary>
internal sealed partial class TableValueView : UserControl
{
    public TableValueView() => AvaloniaXamlLoader.Load(this);
}
