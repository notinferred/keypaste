using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Items;

/// <summary>The fields a link can be made to, each a row, and what agents get through one under them.</summary>
internal sealed partial class FieldPicks : UserControl
{
    public FieldPicks() => AvaloniaXamlLoader.Load(this);
}
