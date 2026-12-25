using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The sheet that stops a tool's own question.</summary>
internal sealed partial class OwnQuestionView : UserControl
{
    public OwnQuestionView() => AvaloniaXamlLoader.Load(this);
}
