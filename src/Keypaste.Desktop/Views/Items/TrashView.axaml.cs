using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Views.Items;

/// <summary>
/// The Trash screen.
/// </summary>
/// <remarks>
/// The chosen item's hidden values are drawn by <see cref="RevealedValue"/>, as the item pane draws them. What is here is the keyboard's
/// place when a narrow width swaps the list for the detail.
/// </remarks>
internal sealed partial class TrashView : UserControl
{
    public TrashView()
    {
        AvaloniaXamlLoader.Load(this);

        this.FindControl<ListDetail>("Split")!.PropertyChanged += (_, e) =>
        {
            if (e.Property == ListDetail.ShowsBackProperty)
            {
                var split = this.FindControl<ListDetail>("Split")!;
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (TopLevel.GetTopLevel(this) is Window { IsVisible: true } window && KeyboardIsHere(window))
                        {
                            Control? next = split.ShowsBack ? this.FindControl<Button>("BackToList") : this.FindControl<ListBox>("TrashRows");
                            next?.Focus(NavigationMethod.Tab);
                        }
                    },
                    DispatcherPriority.Loaded);
            }
        };
    }

    private bool KeyboardIsHere(Window window) => window.FocusManager?.GetFocusedElement() is not Visual focused || this.IsVisualAncestorOf(focused);
}
