using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>The app's update notice: drawn among the shell's notices, and at the unlock screen's foot.</summary>
internal sealed partial class UpdateNoticeView : UserControl
{
    public UpdateNoticeView() => AvaloniaXamlLoader.Load(this);
}
