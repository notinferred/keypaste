using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A keypaste mark drawn from its outlines: the ink, and for the wordmark its square dot.
/// </summary>
/// <remarks>
/// The outlines are the brand's artwork, written into <c>Theme/Icons/BrandOutlines.axaml</c> by <c>scripts/brand-outlines.py</c>.
/// The mark's size is its whole view box, clear space included, kept in proportion and centred in its bounds; a set Height
/// gives its width, a set Width its height, and with neither it takes its default height. Geometry and brushes come from
/// <c>Theme/Icons/Brand.axaml</c>.
/// </remarks>
internal abstract class BrandOutline : Control
{
    /// <summary>The mark reads one way under every culture.</summary>
    protected override bool BypassFlowDirectionPolicies => true;

    internal static readonly StyledProperty<Geometry?> InkGeometryProperty =
        AvaloniaProperty.Register<BrandOutline, Geometry?>(nameof(InkGeometry));

    internal static readonly StyledProperty<Geometry?> DotGeometryProperty =
        AvaloniaProperty.Register<BrandOutline, Geometry?>(nameof(DotGeometry));

    internal static readonly StyledProperty<IBrush?> InkBrushProperty =
        AvaloniaProperty.Register<BrandOutline, IBrush?>(nameof(InkBrush));

    internal static readonly StyledProperty<IBrush?> DotBrushProperty =
        AvaloniaProperty.Register<BrandOutline, IBrush?>(nameof(DotBrush));

    internal static readonly StyledProperty<Rect> ViewBoxProperty =
        AvaloniaProperty.Register<BrandOutline, Rect>(nameof(ViewBox));

    static BrandOutline()
    {
        AffectsRender<BrandOutline>(ViewBoxProperty, InkGeometryProperty, DotGeometryProperty, InkBrushProperty, DotBrushProperty);
        AffectsMeasure<BrandOutline>(ViewBoxProperty);
    }

    /// <summary>The artwork's whole box in its own units, clear space included.</summary>
    internal Rect ViewBox
    {
        get => GetValue(ViewBoxProperty);
        set => SetValue(ViewBoxProperty, value);
    }

    internal Geometry? InkGeometry
    {
        get => GetValue(InkGeometryProperty);
        set => SetValue(InkGeometryProperty, value);
    }

    internal Geometry? DotGeometry
    {
        get => GetValue(DotGeometryProperty);
        set => SetValue(DotGeometryProperty, value);
    }

    internal IBrush? InkBrush
    {
        get => GetValue(InkBrushProperty);
        set => SetValue(InkBrushProperty, value);
    }

    internal IBrush? DotBrush
    {
        get => GetValue(DotBrushProperty);
        set => SetValue(DotBrushProperty, value);
    }

    /// <summary>The height the mark takes when neither its Width nor its Height is set.</summary>
    protected abstract double DefaultHeight { get; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var box = ViewBox;

        if (box.Width <= 0 || box.Height <= 0)
        {
            return default;
        }

        var aspect = box.Width / box.Height;

        if (!double.IsNaN(Height))
        {
            return new Size(Height * aspect, Height);
        }

        if (!double.IsNaN(Width))
        {
            return new Size(Width, Width / aspect);
        }

        return new Size(DefaultHeight * aspect, DefaultHeight);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var box = ViewBox;

        if (box.Width <= 0 || box.Height <= 0)
        {
            return;
        }

        var scale = Math.Min(Bounds.Width / box.Width, Bounds.Height / box.Height);
        var matrix = Matrix.CreateTranslation(-box.X, -box.Y)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation((Bounds.Width - (box.Width * scale)) / 2, (Bounds.Height - (box.Height * scale)) / 2);

        using (context.PushTransform(matrix))
        {
            if (InkGeometry is not null)
            {
                context.DrawGeometry(InkBrush, null, InkGeometry);
            }

            if (DotGeometry is not null)
            {
                context.DrawGeometry(DotBrush, null, DotGeometry);
            }
        }
    }
}

/// <summary>The Iris mark, one colour, the same artwork at every size. Never set beside the wordmark.</summary>
internal sealed class BrandMark : BrandOutline
{
    /// <summary>The mark reads one way under every culture.</summary>
    protected override bool BypassFlowDirectionPolicies => true;

    protected override double DefaultHeight => 22;
}

/// <summary>The wordmark: "keypaste" with its square dot. Never set beside the mark.</summary>
internal sealed class BrandWordmark : BrandOutline
{
    /// <summary>The mark reads one way under every culture.</summary>
    protected override bool BypassFlowDirectionPolicies => true;

    protected override double DefaultHeight => 20;
}
