using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Settings;

/// <summary>Settings › About › Diagnostics: the vault, keypaste's home and the version in use, and crash reports.</summary>
internal sealed partial class DiagnosticsView : UserControl
{
    public DiagnosticsView() => AvaloniaXamlLoader.Load(this);
}
