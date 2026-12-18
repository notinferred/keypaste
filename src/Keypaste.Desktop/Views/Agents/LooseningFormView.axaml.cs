using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The confirmation of a change that gives agents more; everything it shows and does is <see cref="ViewModels.Agents.LooseningForm"/>'s.</summary>
internal sealed partial class LooseningFormView : UserControl
{
    public LooseningFormView() => AvaloniaXamlLoader.Load(this);
}
