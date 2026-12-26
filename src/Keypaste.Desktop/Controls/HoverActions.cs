using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Keypaste.Desktop.Controls;

/// <summary>Actions held in place for the mouse and Tab, drawn while their row has the pointer or keyboard.</summary>
internal sealed class HoverActions : ContentControl
{
    /// <summary>The nearest row sets this for its actions. A selected history row and a just-copied cell keep theirs showing.</summary>
    public static readonly AttachedProperty<bool> ActiveProperty =
        AvaloniaProperty.RegisterAttached<HoverActions, Control, bool>("Active", inherits: true);

    public static bool GetActive(Control control) => control.GetValue(ActiveProperty);

    public static void SetActive(Control control, bool active) => control.SetValue(ActiveProperty, active);

    /// <summary>An icon slot stays faintly visible while a worded action disappears.</summary>
    internal static readonly StyledProperty<bool> FaintProperty =
        AvaloniaProperty.Register<HoverActions, bool>(nameof(Faint));

    internal bool Faint
    {
        get => GetValue(FaintProperty);
        set => SetValue(FaintProperty, value);
    }

    /// <summary>What stands last, after the actions and the Edit key, so the keys that show with the keyboard never move it.</summary>
    internal static readonly StyledProperty<Control?> MoreProperty =
        FieldCell.MoreProperty.AddOwner<HoverActions>();

    internal Control? More
    {
        get => GetValue(MoreProperty);
        set => SetValue(MoreProperty, value);
    }

    internal static readonly StyledProperty<bool> KeyHintsProperty =
        FieldCell.KeyHintsProperty.AddOwner<HoverActions>();

    internal bool KeyHints
    {
        get => GetValue(KeyHintsProperty);
        set => SetValue(KeyHintsProperty, value);
    }

    // What gives way as the row narrows: first the Edit key, which is no button's, then the buttons' words and keys.
    private enum Room
    {
        All,
        Buttons,
        Icons,
    }

    private Room _room;
    private double _withAll;
    private double _withButtons;
    private Control? _editHint;

    public HoverActions() => AddHandler(SelectingItemsControl.SelectionChangedEvent, OnSelectionChanged);

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source is ComboBox && Classes.Contains("persistent"))
        {
            RemeasureWords();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ActiveProperty)
        {
            PseudoClasses.Set(":revealed", change.GetNewValue<bool>());
        }
        else if (change.Property == FaintProperty)
        {
            PseudoClasses.Set(":faint", change.GetNewValue<bool>());
        }
        else if (change.Property == KeyHintsProperty)
        {
            PseudoClasses.Set(":keys", change.GetNewValue<bool>());
            RemeasureWords();
        }
        else if (change.Property == MoreProperty)
        {
            PseudoClasses.Set(":more", change.NewValue is not null);
            RemeasureWords();
        }
        else if (change.Property == ContentProperty)
        {
            RemeasureWords();
        }
    }

    // A different action or label needs its own measurement, even if it arrived in a narrow row.
    internal void RemeasureWords()
    {
        SetRoom(Room.All);
    }

    // Decide from the width actually arranged. Remember each width as it was measured, so hiding a part cannot make it fit again. Says whether what shows changed.
    internal bool Fit(double available, double required)
    {
        if (_room == Room.All)
        {
            _withAll = required;
            _withButtons = required - (_editHint is { IsVisible: true } hint ? hint.DesiredSize.Width : 0);
        }

        return SetRoom(_withAll <= available + 0.5 ? Room.All : _withButtons <= available + 0.5 ? Room.Buttons : Room.Icons);
    }

    private bool SetRoom(Room room)
    {
        if (room == _room)
        {
            return false;
        }

        _room = room;
        PseudoClasses.Set(":buttons-only", room != Room.All);
        PseudoClasses.Set(":tight", room == Room.Icons);
        return true;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _editHint = e.NameScope.Find<Control>("EditHint");
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        if (Content is Grid grid && Classes.Contains("persistent"))
        {
            // An add row keeps its inputs and picker available, yielding only the picker's selected words.
            var shown = grid.Children.Where(child => child.IsVisible).ToList();
            if (shown.Count > 0)
            {
                var left = Math.Min(0, shown.Min(child => child.Bounds.Left));
                Fit(grid.Bounds.Width, shown.Max(child => child.Bounds.Right) - left);
            }
        }

        return arranged;
    }
}
