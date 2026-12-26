using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Lays a plain sheet in keypaste's window colour over what a Mac window holds. A Mac can put a hidden window back on the screen with an old
/// picture although newer ones were drawn while it was away. The window itself, its focus and what a screen reader finds stay as they are.
/// </summary>
/// <remarks>
/// A prompt's window is clear around its card, so there the sheet takes the card's place, shape and colour. A lock closes the prompts a value
/// can show on; the unlock card stays, with what is typed on it as dots. The windows of keypaste's terms hold no value and get none.
/// </remarks>
internal sealed class MacWindowCover : IWindowCover
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";

    // CALayer's flexible width and height.
    private const nint _fills = 2 | 16;

    // Over every layer the window draws in.
    private const double _onTop = 100_000;

    // NSWindowOcclusionStateVisible.
    private const nint _inSight = 1 << 1;

    private readonly Dictionary<Window, nint> _sheets = [];

    // One cover lives as long as the app; a block carries nothing to tell two apart by.
    private static MacWindowCover? _heard;
    private static readonly Told _onHiding = (_, _) => _heard?.AppHiding?.Invoke();
    private static readonly Told _onReturned = (_, _) => _heard?.AppReturned?.Invoke();
    private static readonly Told _onSight = (_, _) => _heard?.SightChanged?.Invoke();
    private static readonly Lazy<bool> _hears = new(() =>
    {
        var center = Send(GetClass(Name("NSNotificationCenter")), Selector("defaultCenter"));
        Hear(center, "NSApplicationWillHideNotification", _onHiding);
        Hear(center, "NSApplicationDidUnhideNotification", _onReturned);
        Hear(center, "NSWindowDidChangeOcclusionStateNotification", _onSight);
        return true;
    });

    internal MacWindowCover()
    {
        _heard = this;
        _ = _hears.Value;
    }

    private delegate void Told(nint block, nint notification);

    /// <inheritdoc/>
    public event Action? AppHiding;

    /// <inheritdoc/>
    public event Action? AppReturned;

    /// <inheritdoc/>
    public event Action? SightChanged;

    /// <inheritdoc/>
    public bool IsInSight(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return window.TryGetPlatformHandle() is { Handle: not 0, HandleDescriptor: "NSWindow" } handle && (Send(handle.Handle, Selector("occlusionState")) & _inSight) != 0;
    }

    /// <inheritdoc/>
    public void Cover(Window window, bool covered)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!covered)
        {
            if (_sheets.Remove(window, out var laid))
            {
                _ = Send(laid, Selector("removeFromSuperlayer"));
                _ = Send(laid, Selector("release"));
            }

            return;
        }

        if (_sheets.ContainsKey(window) || window.TryGetPlatformHandle() is not { Handle: not 0, HandleDescriptor: "NSWindow" } handle || Shape(window) is not { } shape)
        {
            return;
        }

        var held = Send(Send(handle.Handle, Selector("contentView")), Selector("layer"));
        var sheet = Send(GetClass(Name("CALayer")), Selector("new"));
        var colour = shape.Colour;
        var native = Send(GetClass(Name("NSColor")), Selector("colorWithSRGBRed:green:blue:alpha:"), colour.R / 255.0, colour.G / 255.0, colour.B / 255.0, 1);
        var top = Asks(held, Selector("contentsAreFlipped")) != 0 ? shape.Place.Top : window.ClientSize.Height - shape.Place.Bottom;
        _ = Send(sheet, Selector("setBackgroundColor:"), Send(native, Selector("CGColor")));
        _ = Send(sheet, Selector("setAutoresizingMask:"), _fills);
        Send(sheet, Selector("setCornerRadius:"), shape.Radius);
        Send(sheet, Selector("setZPosition:"), _onTop);
        Send(sheet, Selector("setFrame:"), new Box(shape.Place.Left, top, shape.Place.Width, shape.Place.Height));
        _ = Send(held, Selector("addSublayer:"), sheet);
        _sheets.Add(window, sheet);
    }

    /// <summary>Where the sheet lies in <paramref name="window"/>, its corners and its colour, or null for a window that gets none.</summary>
    internal static (Rect Place, double Radius, Color Colour)? Shape(Window window)
    {
        if (window is not PromptWindow)
        {
            return (new Rect(window.ClientSize), 0, Token.Of<ISolidColorBrush>("KpWindow").Color);
        }

        return window.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => border.Classes.Contains("claim")) is { Background: ISolidColorBrush { Color: var surface } } card
            && card.TransformToVisual(window) is { } placed
            ? (new Rect(card.Bounds.Size).TransformToAABB(placed), card.CornerRadius.TopLeft * placed.M11, surface)
            : null;
    }

    private static void Hear(nint center, string name, Told told)
    {
        var words = Send(GetClass(Name("NSString")), Selector("stringWithUTF8String:"), Name(name));
        _ = Send(center, Selector("addObserverForName:object:queue:usingBlock:"), words, 0, 0, MacBlock.Of(Marshal.GetFunctionPointerForDelegate(told)));
    }

    private static byte[] Name(string name) => Encoding.UTF8.GetBytes(name + '\0');

    private static nint Selector(string name) => Selector(Name(name));

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Box(double X, double Y, double Width, double Height);

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern nint GetClass(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern nint Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern byte Asks(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, byte[] argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint first, nint second, nint third, nint fourth);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, double argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, Box argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, double red, double green, double blue, double alpha);
}
