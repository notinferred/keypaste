using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>A card's head: who asks and what for, as it names itself, the app keypaste read that in, and the waiting line's place and arrows.</summary>
internal sealed partial class AgentCardHead : UserControl
{
    public AgentCardHead() => AvaloniaXamlLoader.Load(this);
}
