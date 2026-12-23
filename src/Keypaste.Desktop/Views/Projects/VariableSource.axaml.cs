using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Where a variable's value comes from, after its dots: "Resend › Test key", or that several items hold it with different values.</summary>
internal sealed partial class VariableSource : UserControl
{
    public VariableSource() => AvaloniaXamlLoader.Load(this);
}
