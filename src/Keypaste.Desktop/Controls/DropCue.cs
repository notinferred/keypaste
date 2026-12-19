using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// What a drag would land on and what it would do (A21): the target framed in the accent on the selection's tint, and a caption saying so
/// with the drop's icon, low in the frame. Drawn over the window and out of its hit testing; its look is its theme's (Theme/Parts).
/// </summary>
internal sealed class DropCue : TemplatedControl
{
    internal static readonly StyledProperty<Thickness> FrameMarginProperty =
        AvaloniaProperty.Register<DropCue, Thickness>(nameof(FrameMargin));

    internal static readonly StyledProperty<double> FrameWidthProperty =
        AvaloniaProperty.Register<DropCue, double>(nameof(FrameWidth));

    internal static readonly StyledProperty<double> FrameHeightProperty =
        AvaloniaProperty.Register<DropCue, double>(nameof(FrameHeight));

    internal static readonly StyledProperty<Thickness> CaptionMarginProperty =
        AvaloniaProperty.Register<DropCue, Thickness>(nameof(CaptionMargin));

    internal static readonly StyledProperty<string?> CaptionProperty =
        AvaloniaProperty.Register<DropCue, string?>(nameof(Caption));

    internal static readonly StyledProperty<string> IconProperty =
        AvaloniaProperty.Register<DropCue, string>(nameof(Icon), "file");

    internal static readonly StyledProperty<double> CaptionRoomProperty =
        AvaloniaProperty.Register<DropCue, double>(nameof(CaptionRoom));

    internal static readonly StyledProperty<double> CaptionLiftProperty =
        AvaloniaProperty.Register<DropCue, double>(nameof(CaptionLift));

    public DropCue()
    {
        IsHitTestVisible = false;
        IsVisible = false;
    }

    /// <summary>Where the target's frame starts in the cue, which covers the window.</summary>
    internal Thickness FrameMargin
    {
        get => GetValue(FrameMarginProperty);
        private set => SetValue(FrameMarginProperty, value);
    }

    internal double FrameWidth
    {
        get => GetValue(FrameWidthProperty);
        private set => SetValue(FrameWidthProperty, value);
    }

    internal double FrameHeight
    {
        get => GetValue(FrameHeightProperty);
        private set => SetValue(FrameHeightProperty, value);
    }

    /// <summary>Where the caption stands in the cue: low in the frame and centred on it, as near as the window's width lets a whole caption.</summary>
    internal Thickness CaptionMargin
    {
        get => GetValue(CaptionMarginProperty);
        private set => SetValue(CaptionMarginProperty, value);
    }

    /// <summary>What dropping does, such as "Import bitwarden_export.json".</summary>
    internal string? Caption
    {
        get => GetValue(CaptionProperty);
        private set => SetValue(CaptionProperty, value);
    }

    /// <summary>The drop's icon by the icon library's ID: what it imports, attaches or opens.</summary>
    internal string Icon
    {
        get => GetValue(IconProperty);
        private set => SetValue(IconProperty, value);
    }

    /// <summary>The widest a caption draws, its words and the toast's sides, which the cue keeps whole inside the window; the theme's.</summary>
    internal double CaptionRoom
    {
        get => GetValue(CaptionRoomProperty);
        set => SetValue(CaptionRoomProperty, value);
    }

    /// <summary>How far over the frame's foot the caption stands; the theme's.</summary>
    internal double CaptionLift
    {
        get => GetValue(CaptionLiftProperty);
        set => SetValue(CaptionLiftProperty, value);
    }

    /// <summary>Frames <paramref name="target"/> and says what dropping on it does.</summary>
    internal void Show(Control target, string caption, string icon = "file")
    {
        ArgumentNullException.ThrowIfNull(target);

        // The part of the target on show, so the frame and its caption never stand past the window's edge.
        var over = this.GetVisualParent() ?? this;
        var at = target.TranslatePoint(default, over) ?? default;
        var shown = new Rect(at, target.Bounds.Size).Intersect(new Rect(over.Bounds.Size));
        FrameMargin = new Thickness(shown.X, shown.Y, 0, 0);
        FrameWidth = shown.Width;
        FrameHeight = shown.Height;

        // Centred on the frame by moving the caption's centre from the window's, no further than leaves room for its widest.
        var room = over.Bounds.Width;
        var shift = Math.Clamp(shown.Center.X - (room / 2), -Math.Max(0, (room - CaptionRoom) / 2), Math.Max(0, (room - CaptionRoom) / 2));
        var under = over.Bounds.Height - shown.Bottom + CaptionLift;
        CaptionMargin = new Thickness(Math.Max(0, 2 * shift), 0, Math.Max(0, -2 * shift), under);
        Caption = caption;
        Icon = icon;
        IsVisible = true;
    }

    internal void Hide() => IsVisible = false;
}
