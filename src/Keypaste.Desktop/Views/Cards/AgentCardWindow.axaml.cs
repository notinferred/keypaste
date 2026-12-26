using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>The window of an agent's request card, whose second step starts every protection of the first one over.</summary>
internal sealed partial class AgentCardWindow : PromptWindow
{
    private bool _isTurning;
    private bool _byKeyboard;

    public AgentCardWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
        Opened += (_, _) => ShowWhatRowsCut();
    }

    internal AgentCardWindow(AgentCardViewModel request)
        : this()
    {
        DataContext = request;
        request.Turning = Turn;
        request.AskedAnew = () => AskAnew(request);
    }

    // A row the person picks from is one line, so what the card's width cuts off it is in Details.
    private void ShowWhatRowsCut()
    {
        UpdateLayout();

        if (DataContext is AgentCardViewModel { HasOptions: true } card
            && this.FindControl<ListBox>("Options")!.GetVisualDescendants().OfType<TextBlock>().Any(text => text.TextLayout.TextLines.Any(line => line.HasCollapsed)))
        {
            card.DetailsOpen = true;
        }
    }

    protected override Control? FirstStop() =>
        DataContext is AgentCardViewModel card ? card switch
        {
            { IsSuggestion: true } => this.FindControl<Button>("Back"),
            { IsChoosing: true } => FirstRow(),
            _ => base.FirstStop(),
        } : null;

    private Button? FirstRow() => this.FindControl<ItemsControl>("Rows")?.GetVisualDescendants().OfType<Button>().FirstOrDefault(row => row.IsEffectivelyVisible);

    // The step's own first control takes the keyboard only from somebody who came by it; a click leaves nothing focused, as the card opened.
    private void AskAnew(AgentCardViewModel request)
    {
        StartOver();

        if (!_isTurning)
        {
            return;
        }

        _isTurning = false;
        FocusManager?.Focus(null);

        if (_byKeyboard)
        {
            Dispatcher.UIThread.Post(() => (request.IsChoosing ? FirstRow() : this.FindControl<Button>("Always"))?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
        }
    }

    // A control that is hidden with its step loses the keyboard, so who had it is read before.
    private void Turn()
    {
        _isTurning = true;
        _byKeyboard = (FocusManager?.GetFocusedElement() as Control)?.Classes.Contains(":focus-visible") == true;
    }
}
