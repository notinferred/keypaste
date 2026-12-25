using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>The desktop logos keep the proportions and transparent margins of their SVG canvases.</summary>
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

    protected override AutomationPeer OnCreateAutomationPeer() => new LogoPeer(this);

    private sealed class LogoPeer(BrandOutline logo) : ControlAutomationPeer(logo)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }

    protected override Size MeasureOverride(Size availableSize) => ViewBox.Size;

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

/// <summary>Iris beside an existing title is decorative, so a screen reader hears the name once.</summary>
internal sealed class BrandMark : BrandOutline
{
    protected override AutomationPeer OnCreateAutomationPeer() => new NoneAutomationPeer(this);
}

/// <summary>Iris and the name as one horizontal logo.</summary>
internal sealed class BrandLockup : BrandOutline;

/// <summary>The outlined name and its square stop.</summary>
internal sealed class BrandWordmark : BrandOutline;
