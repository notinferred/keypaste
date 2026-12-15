using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views;

/// <summary>The confirmation of a change that gives agents more; everything it shows and does is <see cref="ViewModels.LooseningForm"/>'s.</summary>
internal sealed partial class LooseningFormView : UserControl
{
    public LooseningFormView() => AvaloniaXamlLoader.Load(this);
}
