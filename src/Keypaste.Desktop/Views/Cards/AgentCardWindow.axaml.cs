using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>The window of an agent's request card.</summary>
internal sealed partial class AgentCardWindow : PromptWindow
{
    // A row laid out at a fraction of a pixel isn't below the edge.
    private const double _rounding = 0.5;

    public AgentCardWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
        this.FindControl<ScrollViewer>("Details")!.ScrollChanged += (scroller, _) => SayWhatIsBelow((ScrollViewer)scroller!);
        Opened += (_, _) => ShowWhatRowsCut();
    }

    internal AgentCardWindow(AgentCardViewModel request)
        : this()
    {
        DataContext = request;
    }

    // Said for as long as Details scrolls, at its end too, so the card doesn't change its height under the person's pointer.
    private void SayWhatIsBelow(ScrollViewer details) =>
        this.FindControl<Control>("MoreBelow")!.IsVisible = details.Extent.Height > details.Viewport.Height + _rounding;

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
}
