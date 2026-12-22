using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>A sheet in a window of its own. The window handles activation and dragging, and the sheet draws the frame.</summary>
internal abstract class SheetWindow : PromptWindow
{
    protected SheetWindow()
    {
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
    }

    protected void FrameSheet()
    {
        var sheet = (SheetBox)Content!;
        Content = null;
        var frame = new SheetFrame(this, sheet);
        Content = frame;

        // Only a body that overflows needs a Tab stop of its own. The terms reader always opens on its text.
        if (this.FindControl<ScrollViewer>("SheetBody") is { } body)
        {
            body.ScrollChanged += (_, _) => body.Focusable = body.Extent.Height > body.Viewport.Height;
        }

        Opened += (_, _) =>
        {
            frame.InvalidateMeasure();
            InterfaceZoom.Changed += frame.InvalidateMeasure;
        };
        Closed += (_, _) => InterfaceZoom.Changed -= frame.InvalidateMeasure;
        PositionChanged += (_, _) => frame.CheckScreen();
        ScalingChanged += (_, _) => frame.CheckScreen();
    }

    // A long document or migration result scrolls at the chosen zoom, which the number of rows must never reduce.
    private sealed class SheetFrame : LayoutTransformControl
    {
        private readonly SheetWindow _window;
        private readonly SheetBox _sheet;
        private Size _workingArea;

        internal SheetFrame(SheetWindow window, SheetBox sheet)
        {
            _window = window;
            _sheet = sheet;
            // Include the space around the sheet for its shadow in the transform.
            Child = new Panel { Children = { sheet } };
        }

        private Size WorkingArea => _window.OpensOn()?.Size ?? Size.Infinity;

        internal void CheckScreen()
        {
            if (WorkingArea != _workingArea)
            {
                InvalidateMeasure();
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _workingArea = WorkingArea;
            var room = availableSize.Constrain(_workingArea);
            var zoom = InterfaceZoom.Factor;
            if (LayoutTransform is not ScaleTransform { ScaleX: var current } || current != zoom)
            {
                LayoutTransform = new ScaleTransform(zoom, zoom);
            }

            _sheet.MaxWidth = Math.Max(0, room.Width / zoom - _sheet.Margin.Left - _sheet.Margin.Right);
            return base.MeasureOverride(room);
        }
    }
}
