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

    internal static readonly StyledProperty<bool> KeyHintsProperty =
        FieldCell.KeyHintsProperty.AddOwner<HoverActions>();

    internal bool KeyHints
    {
        get => GetValue(KeyHintsProperty);
        set => SetValue(KeyHintsProperty, value);
    }

    private double _withWords;
    private bool _tight;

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
        else if (change.Property == ContentProperty)
        {
            RemeasureWords();
        }
    }

    // A different action or label needs its own measurement, even if it arrived in a narrow row.
    internal void RemeasureWords()
    {
        if (_tight)
        {
            SetTight(false);
        }
    }

    // Decide from the width actually arranged. Remember the width with words so hiding them cannot make them fit again.
    internal void Fit(double available, double required)
    {
        if (!_tight)
        {
            _withWords = required;
        }

        var tight = _withWords > available + 0.5;
        if (tight != _tight)
        {
            SetTight(tight);
        }
    }

    private void SetTight(bool tight)
    {
        _tight = tight;
        PseudoClasses.Set(":tight", tight);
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
