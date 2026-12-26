using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>A list can identify headings by their type or bind each container's heading and divider to its row.</summary>
internal sealed class ListRow : AvaloniaObject
{
    public static readonly AttachedProperty<Type?> HeadingTypeProperty =
        AvaloniaProperty.RegisterAttached<ListRow, ListBox, Type?>("HeadingType");

    public static readonly AttachedProperty<bool> IsHeadingProperty =
        AvaloniaProperty.RegisterAttached<ListRow, ListBoxItem, bool>("IsHeading");

    public static readonly AttachedProperty<bool> HasDividerProperty =
        AvaloniaProperty.RegisterAttached<ListRow, ListBoxItem, bool>("HasDivider");

    static ListRow()
    {
        HeadingTypeProperty.Changed.AddClassHandler<ListBox>(OnHeadingTypeChanged);
        IsHeadingProperty.Changed.AddClassHandler<ListBoxItem>((row, change) => row.Classes.Set("heading", change.NewValue is true));
    }

    private ListRow()
    {
    }

    public static Type? GetHeadingType(ListBox list) => list.GetValue(HeadingTypeProperty);

    public static void SetHeadingType(ListBox list, Type? value) => list.SetValue(HeadingTypeProperty, value);

    public static bool GetIsHeading(ListBoxItem row) => row.GetValue(IsHeadingProperty);

    public static void SetIsHeading(ListBoxItem row, bool value) => row.SetValue(IsHeadingProperty, value);

    public static bool GetHasDivider(ListBoxItem row) => row.GetValue(HasDividerProperty);

    public static void SetHasDivider(ListBoxItem row, bool value) => row.SetValue(HasDividerProperty, value);

    private static void OnHeadingTypeChanged(ListBox list, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.OldValue is Type)
        {
            list.ContainerPrepared -= OnPrepared;
            list.ContainerClearing -= OnClearing;
        }

        if (change.NewValue is Type)
        {
            list.ContainerPrepared += OnPrepared;
            list.ContainerClearing += OnClearing;
        }

        foreach (var row in list.GetRealizedContainers().OfType<ListBoxItem>())
        {
            Mark(list, row);
        }
    }

    private static void OnPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (sender is ListBox list && e.Container is ListBoxItem row)
        {
            Mark(list, row);
        }
    }

    // A row kept for reuse gives up its heading's name and keyboard behaviour, and its item, which a locked vault's list must not leave behind.
    private static void OnClearing(object? sender, ContainerClearingEventArgs e)
    {
        e.Container.ClearValue(IsHeadingProperty);
        e.Container.ClearValue(StyledElement.DataContextProperty);
    }

    private static void Mark(ListBox list, ListBoxItem row)
    {
        if (GetHeadingType(list)?.IsInstanceOfType(row.DataContext) == true)
        {
            SetIsHeading(row, true);
        }
        else
        {
            row.ClearValue(IsHeadingProperty);
        }
    }
}
