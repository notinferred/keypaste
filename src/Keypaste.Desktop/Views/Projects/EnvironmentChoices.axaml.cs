using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The environments a .env can hold, in a menu that closes as one is chosen.</summary>
internal sealed partial class EnvironmentChoices : UserControl
{
    internal static readonly StyledProperty<IEnumerable<EnvironmentChoice>?> ItemsSourceProperty =
        AvaloniaProperty.Register<EnvironmentChoices, IEnumerable<EnvironmentChoice>?>(nameof(ItemsSource));

    /// <summary>Hides the mark of a choice not made and keeps its room.</summary>
    public static readonly IValueConverter Shown = new FuncValueConverter<bool, double>(shown => shown ? 1 : 0);

    public EnvironmentChoices()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(Button.ClickEvent, (_, _) => this.FindLogicalAncestorOfType<Popup>()?.Close(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    internal IEnumerable<EnvironmentChoice>? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }
}
