using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// What a drag would land on and what it would do (A21): the target framed in the accent on the selection's tint, and a caption saying so
/// with the drop's icon, low in the frame. Drawn over the window and out of its hit testing; its look is its theme's (Theme/Parts), where
/// <c>:row</c> is a target that is a list's row.
/// </summary>
[PseudoClasses(":row")]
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

    internal static readonly StyledProperty<Thickness> PointerMarginProperty =
        AvaloniaProperty.Register<DropCue, Thickness>(nameof(PointerMargin));

    internal static readonly StyledProperty<double> PointerOffsetProperty =
        AvaloniaProperty.Register<DropCue, double>(nameof(PointerOffset));

    internal static readonly StyledProperty<string?> CaptionWordsProperty =
        AvaloniaProperty.Register<DropCue, string?>(nameof(CaptionWords));

    // The caption a whole window's cue writes by the pointer, measured to keep it inside the window.
    private Control? _pointerCaption;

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

    /// <summary>Where the caption stands in the cue: low in the frame, or over a row, and centred on it, as near as the window's width lets a whole caption.</summary>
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

    /// <summary>How far over the frame's foot the caption stands, or over the top of a row, which it would cover; the theme's.</summary>
    internal double CaptionLift
    {
        get => GetValue(CaptionLiftProperty);
        set => SetValue(CaptionLiftProperty, value);
    }

    /// <summary>Where the pointer stands in the cue, which a whole window's cue writes its caption by (A01).</summary>
    internal Thickness PointerMargin
    {
        get => GetValue(PointerMarginProperty);
        private set => SetValue(PointerMarginProperty, value);
    }

    /// <summary>How far right of and under the pointer a caption by it stands; the theme's.</summary>
    internal double PointerOffset
    {
        get => GetValue(PointerOffsetProperty);
        set => SetValue(PointerOffsetProperty, value);
    }

    /// <summary>The caption's machine words, such as the file's name, set in the monospace; null for none.</summary>
    internal string? CaptionWords
    {
        get => GetValue(CaptionWordsProperty);
        private set => SetValue(CaptionWordsProperty, value);
    }

    /// <summary>
    /// Frames <paramref name="target"/> and says what dropping on it does; with <paramref name="pointer"/>, where the pointer stands on the target,
    /// a whole window's cue says it there.
    /// </summary>
    internal void Show(Control target, string caption, string icon = "file", Point? pointer = null, string? words = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        var isRow = target is ListBoxItem;
        PseudoClasses.Set(":row", isRow);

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
        var under = over.Bounds.Height - (isRow ? shown.Top : shown.Bottom) + CaptionLift;
        CaptionMargin = new Thickness(Math.Max(0, 2 * shift), 0, Math.Max(0, -2 * shift), under);
        Caption = caption;
        CaptionWords = words;

        // By the pointer, as far right and down as keeps the whole caption in the window.
        var by = pointer is { } point ? target.TranslatePoint(point, over) ?? point : shown.Center;
        ApplyTemplate();
        _pointerCaption?.Measure(Size.Infinity);
        var size = _pointerCaption is { } measured ? measured.DesiredSize.Deflate(measured.Margin) : default;
        PointerMargin = new Thickness(
            Math.Clamp(by.X + PointerOffset, 0, Math.Max(0, over.Bounds.Width - size.Width)),
            Math.Clamp(by.Y + PointerOffset, 0, Math.Max(0, over.Bounds.Height - size.Height)),
            0,
            0);
        Icon = icon;
        IsVisible = true;
    }

    internal void Hide() => IsVisible = false;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnApplyTemplate(e);
        _pointerCaption = e.NameScope.Find<Control>("PointerCaption");
    }
}
