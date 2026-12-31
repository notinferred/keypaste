using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>The window of the question whether a tool is still the person's.</summary>
internal sealed partial class ToolQuestionWindow : PromptWindow
{
    public ToolQuestionWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ToolQuestionWindow(ToolQuestionViewModel request)
        : this() => DataContext = request;

    protected override Control? FirstStop() => this.FindControl<Button>("No");
}
