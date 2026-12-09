using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views;

/// <summary>A claim card's header: keypaste's mark and name, then who is asking, as it names itself, and the app keypaste read that in.</summary>
internal sealed partial class PromptHead : UserControl
{
    public PromptHead() => AvaloniaXamlLoader.Load(this);
}
