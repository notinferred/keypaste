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
    public AgentCardWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal AgentCardWindow(AgentCardViewModel request)
        : this()
    {
        DataContext = request;
        request.AskedAnew = () => AskAnew(request);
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
        var focused = FocusManager?.GetFocusedElement() as Control;
        var byKeyboard = focused?.Classes.Contains(":focus-visible") == true;
        var changesStep = focused?.Name is "Always" or "Back";
        StartOver();

        if (!changesStep)
        {
            return;
        }

        FocusManager?.Focus(null);

        if (byKeyboard)
        {
            Dispatcher.UIThread.Post(() => (request.IsChoosing ? FirstRow() : this.FindControl<Button>("Always"))?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
        }
    }
}
