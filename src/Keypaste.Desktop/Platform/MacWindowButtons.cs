using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Media;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Centres macOS's own close, minimize and zoom buttons in the title bar the app draws, which is taller than macOS's. macOS still draws and runs
/// them, and in full screen, where they come down with the menu bar, it places them too.
/// </summary>
/// <remarks>
/// AppKit has no setting for this: a toolbar moves the buttons to a height macOS picks by the toolbar's style and its own version, and a title bar
/// accessory never moves them. AppKit puts them back whenever it lays out the title bar, such as on a resize, so a hidden view in the
/// window hears them move and places them again in the same layout pass, before anything is drawn. Avalonia's own <c>MacOSTrafficLightsHost</c> works
/// the same way and replaces this class once a release carries it.
/// </remarks>
internal sealed class MacWindowButtons
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const nint _fullScreen = 1 << 14;
    private const nint _titleVisible = 0;
    private const nint _titleHidden = 1;

    private delegate void Told(nint self, nint selector);

    private delegate void Noticed(nint self, nint selector, nint notification);

    // Held for the life of the process, as the class made from them calls them.
    private static readonly Told _onLayout = OnLayout;
    private static readonly Noticed _onMoved = OnMoved;
    private static readonly Lazy<nint> _keeperClass = new(MakeKeeperClass);
    private static readonly Dictionary<nint, MacWindowButtons> _byKeeper = [];

    private readonly nint _window;
    private readonly nint _keeper;
    private nint[] _watched = [];
    private ButtonGroup? _group;
    private double _barHeight;
    private double _inset;
    private FlowDirection _direction;
    private bool _placing;
    private bool _placed;

    private MacWindowButtons(nint window)
    {
        _window = window;
        _keeper = Send(Send(_keeperClass.Value, Sel("alloc")), Sel("init"));
        _byKeeper[_keeper] = this;
        _ = Send(_keeper, Sel("setHidden:"), 1);
        _ = Send(Send(window, Sel("contentView")), Sel("addSubview:"), _keeper);

        // The window holds it from here, so it goes with the window.
        _ = Send(_keeper, Sel("release"));
    }

    /// <summary>The buttons of a macOS window, or null for a window of another platform.</summary>
    /// <param name="window">The window, which draws its own title bar.</param>
    /// <returns>What places its buttons.</returns>
    internal static MacWindowButtons? Of(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return OperatingSystem.IsMacOS() && window.TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } handle ? new MacWindowButtons(handle.Handle) : null;
    }

    /// <summary>Centres the buttons in a bar of this height at the window's top, and keeps them there.</summary>
    /// <param name="barHeight">The bar's height in points.</param>
    /// <param name="inset">The room before the first button, from the window's edge.</param>
    /// <param name="direction">Which way the window's content runs: the buttons sit at its start.</param>
    internal void Centre(double barHeight, double inset, FlowDirection direction)
    {
        _barHeight = barHeight;
        _inset = inset;
        _direction = direction;
        Place();
    }

    /// <summary>Lets the window go, as it has closed.</summary>
    internal void Forget() => _byKeeper.Remove(_keeper);

    private void Place()
    {
        _placing = true;

        if ((Send(_window, Sel("styleMask")) & _fullScreen) != 0)
        {
            HandBack();
        }
        else if (FindViews() is { } views)
        {
            // Measured only while they stand where macOS put them, since it moves them one at a time.
            _group ??= ButtonGroup.Measure(FrameOf(views.Close), FrameOf(views.Minimize), FrameOf(views.Zoom));
            Watch(views);
            Move(views, _group.Value);
            _placed = true;
        }

        _placing = false;
    }

    private void Move(Views views, ButtonGroup group)
    {
        var window = FrameOf(_window);
        var layout = RectOf(_window, Sel("contentLayoutRect"));
        var scale = SendForDouble(_window, Sel("backingScaleFactor"));
        var top = group.TopIn(_barHeight, scale);

        // A button is pressed and lit only inside the title bar's own view, so that grows to hold them.
        var height = Math.Min(window.Height, Math.Max(window.Height - layout.Y - layout.Height, top + group.Height + group.Under));
        var container = FrameOf(views.Container);
        Send(views.Container, Sel("setFrame:"), new CgRect(container.X, window.Height - height, container.Width, height));

        var bar = RectOf(views.TitleBar, Sel("bounds"));
        Span<nint> buttons = [views.Close, views.Minimize, views.Zoom];

        for (var index = 0; index < buttons.Length; index++)
        {
            Send(buttons[index], Sel("setFrameOrigin:"), new CgPoint(group.LeftOf(index, _inset, bar.Width, _direction), bar.Height - top - group.Height));
        }

        // A moved view keeps the old place for the pointer until told.
        foreach (var view in (ReadOnlySpan<nint>)[views.Container, views.TitleBar, .. buttons])
        {
            _ = Send(view, Sel("updateTrackingAreas"));
        }
    }

    private void HandBack()
    {
        if (!_placed)
        {
            return;
        }

        _placed = false;

        // Changing the title's visibility is what makes macOS lay out its title bar again.
        var shown = Send(_window, Sel("titleVisibility"));
        _ = Send(_window, Sel("setTitleVisibility:"), shown == _titleVisible ? _titleHidden : _titleVisible);
        _ = Send(_window, Sel("setTitleVisibility:"), shown);
    }

    // macOS makes the buttons anew when the window's style changes, so they are looked up each time.
    private Views? FindViews()
    {
        nint Button(nint kind) => Send(_window, Sel("standardWindowButton:"), kind);

        var (close, minimize, zoom) = (Button(0), Button(1), Button(2));
        var bar = close == 0 ? 0 : Send(close, Sel("superview"));
        var container = bar == 0 ? 0 : Send(bar, Sel("superview"));

        return container != 0 && minimize != 0 && zoom != 0 && Send(minimize, Sel("superview")) == bar && Send(zoom, Sel("superview")) == bar
            ? new Views(container, bar, close, minimize, zoom)
            : null;
    }

    private void Watch(Views views)
    {
        nint[] wanted = [views.Container, views.Close, views.Minimize, views.Zoom];

        if (wanted.AsSpan().SequenceEqual(_watched))
        {
            return;
        }

        var center = Send(Class("NSNotificationCenter"), Sel("defaultCenter"));
        var moved = Send(Class("NSString"), Sel("stringWithUTF8String:"), "NSViewFrameDidChangeNotification\0"u8.ToArray());
        _ = Send(center, Sel("removeObserver:"), _keeper);

        foreach (var view in wanted)
        {
            _ = Send(center, Sel("addObserver:selector:name:object:"), _keeper, Sel("buttonsMoved:"), moved, view);
        }

        _watched = wanted;
    }

    private static nint MakeKeeperClass()
    {
        var made = AllocateClass(Class("NSView"), "KeypasteWindowButtonsKeeper\0"u8.ToArray(), 0);
        _ = AddMethod(made, Sel("layout"), Marshal.GetFunctionPointerForDelegate(_onLayout), "v@:\0"u8.ToArray());
        _ = AddMethod(made, Sel("buttonsMoved:"), Marshal.GetFunctionPointerForDelegate(_onMoved), "v@:@\0"u8.ToArray());
        RegisterClass(made);
        return made;
    }

    private static void OnLayout(nint self, nint selector)
    {
        var parent = new Super(self, Class("NSView"));
        SendSuper(ref parent, selector);

        if (_byKeeper.TryGetValue(self, out var buttons))
        {
            buttons.Place();
        }
    }

    // macOS ignores a view moved while it says it moved, so the place is taken back in the layout pass that follows.
    private static void OnMoved(nint self, nint selector, nint notification)
    {
        if (_byKeeper.TryGetValue(self, out var buttons) && !buttons._placing)
        {
            _ = Send(self, Sel("setNeedsLayout:"), 1);
        }
    }

    private static CgRect FrameOf(nint receiver) => RectOf(receiver, Sel("frame"));

    private static CgRect RectOf(nint receiver, nint selector)
    {
        // A 32-byte struct comes back in registers on Apple silicon and through the stret entry on Intel.
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return SendForRect(receiver, selector);
        }

        SendForRectStret(out var rect, receiver, selector);
        return rect;
    }

    private static nint Class(string name) => GetClass(Encoding.UTF8.GetBytes(name + '\0'));

    private static nint Sel(string name) => Selector(Encoding.UTF8.GetBytes(name + '\0'));

    private readonly record struct Views(nint Container, nint TitleBar, nint Close, nint Minimize, nint Zoom);

    /// <summary>The three buttons as macOS sizes and spaces them, which differs by its version, close first.</summary>
    /// <param name="Offsets">How far each is from close.</param>
    /// <param name="Width">One button's width.</param>
    /// <param name="Height">One button's height.</param>
    /// <param name="Under">The room macOS keeps under them in its own title bar.</param>
    internal readonly record struct ButtonGroup(IReadOnlyList<double> Offsets, double Width, double Height, double Under)
    {
        internal static ButtonGroup Measure(CgRect close, CgRect minimize, CgRect zoom) =>
            new([0, Math.Abs(minimize.X - close.X), Math.Abs(zoom.X - close.X)], close.Width, close.Height, Math.Max(0, close.Y));

        /// <summary>The room over the buttons that centres them in a bar, on a whole pixel so they stay sharp.</summary>
        internal double TopIn(double barHeight, double scale) => Math.Floor(Math.Max(0, barHeight - Height) / 2 * scale) / scale;

        /// <summary>A button's left edge in a title bar this wide, close nearest the edge the content starts at.</summary>
        internal double LeftOf(int button, double inset, double barWidth, FlowDirection direction) =>
            direction == FlowDirection.RightToLeft ? barWidth - inset - Offsets[button] - Width : inset + Offsets[button];
    }

    /// <summary>AppKit's rectangle, its origin at the bottom left.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct CgRect(double X, double Y, double Width, double Height);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CgPoint(double X, double Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Super(nint Receiver, nint Class);

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern nint GetClass(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern nint Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_allocateClassPair")]
    private static extern nint AllocateClass(nint superclass, byte[] name, nuint extraBytes);

    [DllImport(_objc, EntryPoint = "objc_registerClassPair")]
    private static extern void RegisterClass(nint made);

    [DllImport(_objc, EntryPoint = "class_addMethod")]
    private static extern byte AddMethod(nint made, nint selector, nint implementation, byte[] types);

    [DllImport(_objc, EntryPoint = "objc_msgSendSuper")]
    private static extern void SendSuper(ref Super parent, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, byte[] argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint first, nint second, nint third, nint fourth);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, CgRect argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, CgPoint argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern double SendForDouble(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern CgRect SendForRect(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendForRectStret(out CgRect rect, nint receiver, nint selector);
}
