using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Views.Items;

/// <summary>The type chip of a field being written, drawn from an <see cref="ViewModels.Items.ITypedField"/>.</summary>
internal sealed partial class FieldTypeChip : UserControl
{
    /// <summary>What a screen reader hears for the chip, such as "Type of NODE_ENV: guessed Text", from its subject, its type and whether that is a guess.</summary>
    public static readonly IMultiValueConverter Spoken = new FuncMultiValueConverter<object?, string?>(parts =>
        parts.ToList() is [string subject, string type, bool guessed] ? UseText.TypeOf(subject, guessed ? UseText.Guessed(type) : type) : null);

    /// <summary>Where the type menu opens: under the chip, unless what sits there, such as a sheet's buttons, has to stay in view.</summary>
    public static readonly StyledProperty<PlacementMode> MenuPlacementProperty =
        AvaloniaProperty.Register<FieldTypeChip, PlacementMode>(nameof(MenuPlacement), PlacementMode.BottomEdgeAlignedRight);

    /// <summary>Goes up as something else asks for the type menu, such as Change type… in the field's menu.</summary>
    public static readonly StyledProperty<int> MenuRequestsProperty =
        AvaloniaProperty.Register<FieldTypeChip, int>(nameof(MenuRequests));

    private readonly Popover _menu;

    public FieldTypeChip()
    {
        AvaloniaXamlLoader.Load(this);
        _menu = (Popover)this.FindControl<Button>("EditedFieldType")!.Flyout!;
        _menu.Placement = MenuPlacement;
    }

    public PlacementMode MenuPlacement
    {
        get => GetValue(MenuPlacementProperty);
        set => SetValue(MenuPlacementProperty, value);
    }

    public int MenuRequests
    {
        get => GetValue(MenuRequestsProperty);
        set => SetValue(MenuRequestsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MenuPlacementProperty)
        {
            _menu.Placement = MenuPlacement;
        }
        else if (change.Property == MenuRequestsProperty && change.GetNewValue<int>() > change.GetOldValue<int>())
        {
            // Below the closing menu's own handoff, which returns the keyboard to its button.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (this.FindControl<Button>("EditedFieldType") is { IsEffectivelyVisible: true } chip)
                    {
                        chip.Focus(NavigationMethod.Tab);
                        _menu.ShowAt(chip);
                    }
                },
                DispatcherPriority.Background);
        }
    }
}
