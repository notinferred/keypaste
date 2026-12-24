using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Suggestions;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Suggestions;

/// <summary>Suggestions: each line of <see cref="SuggestionsViewModel"/>, its button and its ×.</summary>
internal sealed partial class SuggestionsView : UserControl
{
    private SuggestionsViewModel? _suggestions;

    public SuggestionsView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _suggestions = DataContext as SuggestionsViewModel;
        _suggestions?.Redrawing += HoldKeyboard;
    }

    // The shell keeps the lines for as long as it lives, past each view of them.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        _suggestions?.Redrawing -= HoldKeyboard;
        _suggestions = null;
    }

    /// <summary>A line that goes with the keyboard on it hands it to the same button of the line now in its place, else to the sidebar's chosen place.</summary>
    private void HoldKeyboard()
    {
        var rows = this.FindControl<ItemsControl>("SuggestionRows")!;

        if (HeldKeyboard.In(rows) is not { Control: Button { Name: { } name } button } held)
        {
            return;
        }

        var at = rows.GetRealizedContainers().TakeWhile(row => !row.IsVisualAncestorOf(button)).Count();
        var shell = this.FindAncestorOfType<ShellView>();

        Dispatcher.UIThread.Post(
            () =>
            {
                var row = rows.ItemCount > 0 ? rows.ContainerFromIndex(Math.Min(at, rows.ItemCount - 1)) : null;

                if (!held.GiveTo(button) && !held.GiveTo(row?.GetVisualDescendants().OfType<Button>().FirstOrDefault(other => other.Name == name)))
                {
                    shell?.FocusChosenRow();
                }
            },
            DispatcherPriority.Loaded);
    }
}
