using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The logins a value can come from, in a popover at its cell.</summary>
internal sealed partial class LoginPickerView : UserControl
{
    public LoginPickerView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => this.FindControl<Control>("FindLogin")?.Focus(), DispatcherPriority.Loaded);
    }
}
