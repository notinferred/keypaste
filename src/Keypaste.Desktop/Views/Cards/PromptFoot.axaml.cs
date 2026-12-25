using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>A card's foot: the always-allow line, the timer and the footer, or the expired state with Dismiss.</summary>
internal sealed partial class PromptFoot : UserControl
{
    public PromptFoot() => AvaloniaXamlLoader.Load(this);
}
