using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The Agents screen; everything it reads and does is <see cref="AgentsViewModel"/>'s.</summary>
internal sealed partial class AgentsView : UserControl
{
    private readonly ListBox _rows;
    private readonly ListDetail _split;
    private AgentsViewModel? _screen;

    public AgentsView()
    {
        AvaloniaXamlLoader.Load(this);

        _rows = this.FindControl<ListBox>("AgentRows")!;
        _rows.AddHandler(TappedEvent, OnRowTapped, RoutingStrategies.Bubble);

        // The row itself takes Return and Space to choose itself, before they come here.
        _rows.AddHandler(KeyDownEvent, OnRowKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        _split = this.FindControl<ListDetail>("Split")!;
        _split.CarryKeyboardTo(this.FindControl<Button>("BackToList")!, _rows);
        this.FindControl<WindowSheet>("ConnectSheet")!.Instead = NextForKeyboard;
        this.FindControl<WaitingForYouView>("WaitingForYou")!.Instead = NextForKeyboard;
        var waiting = this.FindControl<ScrollViewer>("Waiting")!;
        this.FindControl<Border>("ListColumn")!.SizeChanged += (_, e) => waiting.MaxHeight = e.NewSize.Height / 2;
        DataContextChanged += (_, _) =>
        {
            _screen?.RefusedGoes -= OnRefusedGoes;
            _screen = DataContext as AgentsViewModel;
            _screen?.RefusedGoes += OnRefusedGoes;
        };
    }

    // A row already chosen doesn't change the selection, so pressing it opens its page here.
    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is IAgentsRow row)
        {
            _screen?.Open(row);
        }
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && (e.Source as Control)?.DataContext is IAgentsRow row)
        {
            _screen?.Open(row);
            e.Handled = true;
        }
    }

    // Read before its row and page go with the keyboard, and given once the list shows again in a narrow window.
    private void OnRefusedGoes()
    {
        if (HeldKeyboard.In(_split) is { } held)
        {
            Dispatcher.UIThread.Post(() => held.GiveTo(NextForKeyboard()), DispatcherPriority.Loaded);
        }
    }

    private Control? NextForKeyboard()
    {
        if (_split.ShowsBack)
        {
            return this.FindControl<Button>("BackToList");
        }

        if (_screen?.Chosen is not { } chosen)
        {
            return this.FindControl<Button>(_screen?.ShowsAll == true ? "OpenAllAgents" : "ConnectFromEmpty");
        }

        _rows.ScrollIntoView(chosen);
        _rows.UpdateLayout();
        return _rows.ContainerFromItem(chosen);
    }
}
