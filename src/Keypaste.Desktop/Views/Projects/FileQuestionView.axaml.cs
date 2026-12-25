using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The questions about a .env on the disk, one at a time.</summary>
internal sealed partial class FileQuestionView : UserControl
{
    public FileQuestionView() => AvaloniaXamlLoader.Load(this);
}
