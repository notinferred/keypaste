using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>An environment's name being typed, in a popover at the button that asked for it.</summary>
internal sealed partial class EnvironmentNameView : UserControl
{
    public EnvironmentNameView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(
            () =>
            {
                if (this.FindControl<TextBox>("EnvironmentName") is { } name && name.Focus())
                {
                    name.SelectAll();
                }
            },
            DispatcherPriority.Loaded);
    }
}
