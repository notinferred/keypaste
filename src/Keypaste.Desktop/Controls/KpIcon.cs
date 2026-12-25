using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// An interface icon from the notinferred icons library, stroked as the library draws it.
/// </summary>
/// <remarks>
/// The library is a stroke set on a 24-unit grid, so a filled <see cref="PathIcon"/> draws it as blobs.
/// Name the icon with <see cref="Icon"/> (<c>Icon="lock"</c> finds <c>Icon.lock</c> in
/// <c>Theme/Icons/Icons.axaml</c>) or pass a geometry as <see cref="Data"/>. At 18 px and below it draws the
/// library's small drawing, <c>Icon.&lt;id&gt;.small</c>, where there is one. The colour is the inherited
/// foreground, so an icon inside a button or a selected row follows its text.
/// </remarks>
internal sealed class KpIcon : Control
{
    private const double _grid = 24;

    /// <summary>The largest displayed size that takes the library's small drawing.</summary>
    private const double _smallUpTo = 18;

    internal static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<KpIcon, Geometry?>(nameof(Data));

    /// <summary>A library interface ID such as <c>lock</c> or <c>key</c>; used when <see cref="Data"/> is not set.</summary>
    internal static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<KpIcon, string?>(nameof(Icon));

    /// <summary>A tool's or service's mark, such as <c>claude</c> (<c>Mark.claude</c> in <c>Theme/Icons/Marks.axaml</c>), filled; <see cref="Icon"/> draws where there is none.</summary>
    internal static readonly StyledProperty<string?> MarkProperty =
        AvaloniaProperty.Register<KpIcon, string?>(nameof(Mark));

    /// <summary>The drawn edge length in pixels: 14 in fields, 16 in lists, 20 in the sidebar.</summary>
    internal static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<KpIcon, double>(nameof(Size));

    /// <summary>The stroke in grid units, scaled with the icon: the library's 1.6 is about 1.07 px at 16 px.</summary>
    internal static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<KpIcon, double>(nameof(StrokeThickness));

    internal static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<KpIcon>();

    /// <summary>Whether <see cref="Data"/> is filled, as a website's mark is, and kept inside the grid, rather than stroked.</summary>
    internal static readonly StyledProperty<bool> IsFilledProperty =
        AvaloniaProperty.Register<KpIcon, bool>(nameof(IsFilled));

    static KpIcon()
    {
        AffectsRender<KpIcon>(DataProperty, IconProperty, MarkProperty, SizeProperty, StrokeThicknessProperty, ForegroundProperty, IsFilledProperty);
        AffectsMeasure<KpIcon>(SizeProperty);
        IconProperty.Changed.AddClassHandler<KpIcon>((icon, _) => icon.InvalidateMirrorTransform());
    }

    internal Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    internal string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    internal string? Mark
    {
        get => GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    internal double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    internal double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    internal bool IsFilled
    {
        get => GetValue(IsFilledProperty);
        set => SetValue(IsFilledProperty, value);
    }

    internal IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>Under right to left only an icon that points a way mirrors: a key or a lock reads the same either way.</summary>
    protected override bool BypassFlowDirectionPolicies => Icon is not ("chevron-left" or "chevron-right" or "arrow-left" or "arrow-right" or "panel-left" or "external-link" or "file-input" or "folder-input" or "log-out");

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var mark = Mark is { Length: > 0 } name && this.TryFindResource($"Mark.{name}", out var drawn) ? drawn as Geometry : null;

        if ((mark ?? Data ?? Named()) is not { } data || Foreground is not { } brush || Size <= 0)
        {
            return;
        }

        var scale = Size / _grid;
        var offset = new Point((Bounds.Width - Size) / 2, (Bounds.Height - Size) / 2);
        var pen = new Pen(brush, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset.X, offset.Y)))
        {
            if (IsFilled || mark is not null)
            {
                using (context.PushClip(new Rect(0, 0, _grid, _grid)))
                {
                    context.DrawGeometry(brush, null, data);
                }
            }
            else
            {
                context.DrawGeometry(null, pen, data);
            }
        }
    }

    private Geometry? Named()
    {
        if (Icon is not { Length: > 0 } name)
        {
            return null;
        }

        if (Size <= _smallUpTo && this.TryFindResource($"Icon.{name}.small", out var small))
        {
            return small as Geometry;
        }

        return this.TryFindResource($"Icon.{name}", out var found) ? found as Geometry : null;
    }
}
