using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>A tip or chooser that stays against its button as the window zooms.</summary>
internal sealed class Popover : Flyout
{
    /// <summary>How far from its button's row it opens, under it or, where there is no room, over it; NaN to open against the button itself.</summary>
    internal static readonly StyledProperty<double> RowGapProperty =
        AvaloniaProperty.Register<Popover, double>(nameof(RowGap), double.NaN);

    internal double RowGap
    {
        get => GetValue(RowGapProperty);
        set => SetValue(RowGapProperty, value);
    }

    /// <summary>How far from its row, or from itself outside one, a box's suggestions open.</summary>
    public static readonly AttachedProperty<double> SuggestionsGapProperty =
        AvaloniaProperty.RegisterAttached<Popover, AutoCompleteBox, double>("SuggestionsGap", double.NaN);

    public static double GetSuggestionsGap(AutoCompleteBox box) => box.GetValue(SuggestionsGapProperty);

    public static void SetSuggestionsGap(AutoCompleteBox box, double value) => box.SetValue(SuggestionsGapProperty, value);

    static Popover() => SuggestionsGapProperty.Changed.AddClassHandler<AutoCompleteBox>((box, _) =>
    {
        box.DropDownOpening -= OnSuggesting;
        box.DropDownOpening += OnSuggesting;
    });

    private static void OnSuggesting(object? sender, EventArgs e)
    {
        if (sender is AutoCompleteBox box && box.GetVisualDescendants().OfType<Popup>().FirstOrDefault() is { CustomPopupPlacementCallback: null } popup)
        {
            popup.Placement = PlacementMode.BottomEdgeAlignedLeft;
            KeepAway(popup, GetSuggestionsGap(box), box.FindAncestorOfType<FieldRow>());
        }
    }

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        ArgumentNullException.ThrowIfNull(placementTarget);
        var shown = base.ShowAtCore(placementTarget, showAtPointer);

        // One that opens beside its button, as a sheet's does, has no row to clear.
        if (shown && double.IsFinite(RowGap) && placementTarget.FindAncestorOfType<FieldRow>() is { } row)
        {
            KeepAway(Popup, RowGap, row);
        }

        return shown;
    }

    internal static bool OpensAboveOrBelow(PlacementMode placement) => Edges(placement) is not null;

    /// <summary>
    /// Stands an open popup <paramref name="gap"/> away from its button, or from the <paramref name="row"/> that holds it, above or below, whichever side
    /// has room, at any zoom. An offset would push one that turns upward over its button, and Avalonia cuts <see cref="Popup.PlacementRect"/> to the
    /// button's own bounds.
    /// </summary>
    internal static void KeepAway(Popup popup, double gap, Control? row = null)
    {
        if (Edges(popup.Placement) is not var (anchor, gravity))
        {
            return;
        }

        popup.CustomPopupPlacementCallback = place =>
        {
            place.Anchor = anchor;
            place.Gravity = gravity;
            var clear = place.AnchorRectangle;

            if (row is not null && popup.PlacementTarget is { } target && row.TranslatePoint(default, target) is { } at)
            {
                clear = new Rect(clear.X, clear.Y + (at.Y * InterfaceZoom.Factor), clear.Width, row.Bounds.Height * InterfaceZoom.Factor);
            }

            place.AnchorRectangle = clear.Inflate(new Thickness(0, gap * InterfaceZoom.Factor));
        };
        popup.Placement = PlacementMode.Custom;
    }

    private static (PopupAnchor Anchor, PopupGravity Gravity)? Edges(PlacementMode placement) => placement switch
    {
        PlacementMode.Top => (PopupAnchor.Top, PopupGravity.Top),
        PlacementMode.Bottom => (PopupAnchor.Bottom, PopupGravity.Bottom),
        PlacementMode.BottomEdgeAlignedLeft => (PopupAnchor.BottomLeft, PopupGravity.BottomRight),
        PlacementMode.BottomEdgeAlignedRight => (PopupAnchor.BottomRight, PopupGravity.BottomLeft),
        _ => null,
    };

    // The target can move with its pane while its bounds in its own row stay the same.
    internal static void FollowResize(Popup popup, Control area)
    {
        if (popup.PlacementTarget is not { } target)
        {
            return;
        }

        var closed = false;
        var original = popup.PlacementRect;
        area.SizeChanged += OnResize;
        popup.Closed += Stop;

        // The old window edge can still constrain the popup until the new layout is complete.
        void OnResize(object? sender, SizeChangedEventArgs e) => Dispatcher.UIThread.Post(PlaceOnTarget, DispatcherPriority.Loaded);

        void PlaceOnTarget()
        {
            if (!closed && popup.IsOpen && target.IsEffectivelyVisible && target.TranslatePoint(default, area) is { } at)
            {
                popup.SetCurrentValue(Popup.PlacementTargetProperty, area);
                popup.PlacementRect = new Rect(at, target.Bounds.Size);
            }
        }

        void Stop(object? sender, EventArgs e)
        {
            closed = true;
            area.SizeChanged -= OnResize;
            popup.Closed -= Stop;
            popup.PlacementRect = original;
            if (ReferenceEquals(popup.PlacementTarget, area))
            {
                popup.SetCurrentValue(Popup.PlacementTargetProperty, target);
            }
        }
    }
}
