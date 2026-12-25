using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>The result of an update, with the other floating reports on the shell and unlock screens.</summary>
internal sealed partial class UpdateResultView : UserControl
{
    public UpdateResultView() => AvaloniaXamlLoader.Load(this);
}
