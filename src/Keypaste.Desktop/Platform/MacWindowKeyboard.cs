using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// The keyboard on a Mac, taken without making keypaste the active app: macOS may decline to switch apps, and then keeps the keyboard in the
/// app in use while AppKit still tells the window it is key. A non-activating <c>NSPanel</c> gets the keyboard over any app, full screen
/// ones included, and closing it gives the keyboard back.
/// </summary>
/// <remarks>
/// Avalonia compiles its window twice, on <c>NSWindow</c> and on <c>NSPanel</c>, starts both alike and asks only for the first, so the card's
/// is answered with the second as it is allocated. A window already made can't become one: in an app that names the macOS 26 SDK, AppKit has
/// put a class of its own on it by then, to observe it. Where Avalonia has no such panel, the card comes up without the keyboard, says so by
/// its box, and takes it at a click, which macOS lets switch apps.
/// </remarks>
internal sealed class MacWindowKeyboard : IWindowKeyboard
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const string _cardPanel = "KeypasteCardPanel";
    private const string _start = "initWithParent:contentRect:styleMask:";
    private const nint _nonactivatingPanel = 1 << 7;
    private const nint _movesToTheSpaceInUse = 1 << 1;
    private const nint _besideFullScreen = 1 << 8;
    private const nint _ignoringOtherApps = 1 << 1;

    // Held, as the class calls it for as long as keypaste runs.
    private static readonly IsKindOf _isKindOf = (instance, _, kind) =>
    {
        for (var type = ClassOf(instance); type != 0; type = Superclass(type))
        {
            if (type == kind)
            {
                return 1;
            }
        }

        return (byte)(kind == Class("AvnWindow") ? 1 : 0);
    };

    // Held, as Avalonia's window class calls it for as long as keypaste runs.
    private static readonly AllocateWithZone _allocate = (type, _, _) =>
    {
        // The first window made while a card is, and only that one, is the card's.
        var made = _makesCard ? CardPanel() : type;
        _makesCard = false;
        return NewInstance(made, 0);
    };

    [ThreadStatic]
    private static bool _makesCard;

    // Its own answer is always current.
    public bool KeysProveIt => false;

    public T Create<T>(Func<T> create)
        where T : Window
    {
        ArgumentNullException.ThrowIfNull(create);

        if (!CanMakePanels())
        {
            return create();
        }

        _makesCard = true;

        try
        {
            return create();
        }
        finally
        {
            _makesCard = false;
        }
    }

    // A click on the panel leaves the app in use as it is, so it can still be read then.
    public void Show(Window card, Action<nint> cameInFront)
    {
        ArgumentNullException.ThrowIfNull(card);

        ShowAside(card, cameInFront);
        Take(card);
    }

    // A panel in front of the app in use is given the keyboard only as it is clicked, and leaves that app the active one then too.
    public void ShowAside(Window card, Action<nint> cameInFront)
    {
        ArgumentNullException.ThrowIfNull(card);

        if (WindowOf(card) is var window && IsPanel(window))
        {
            _ = Send(window, "setHidesOnDeactivate:", 0);
            _ = Send(window, "setCollectionBehavior:", _movesToTheSpaceInUse | _besideFullScreen);
        }

        // Shown active, Avalonia would ask macOS to switch apps.
        card.ShowActivated = false;
        card.Show();

        // Avalonia sets the style again as it shows the window.
        if (IsPanel(window))
        {
            _ = Send(window, "setStyleMask:", Send(window, "styleMask") | _nonactivatingPanel);
        }
    }

    public void Take(Window card)
    {
        ArgumentNullException.ThrowIfNull(card);

        if (card.TryGetPlatformHandle() is not IMacOSTopLevelPlatformHandle { NSWindow: var window, NSView: var view } || !IsPanel(window))
        {
            return;
        }

        // Avalonia sets the style again as it shows the window.
        _ = Send(window, "setStyleMask:", Send(window, "styleMask") | _nonactivatingPanel);
        _ = Send(window, "makeKeyAndOrderFront:", 0);
        _ = Send(window, "makeFirstResponder:", view);
    }

    public bool Holds(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return WindowOf(window) is var native and not 0 && Is(native, "isKeyWindow") && (IsPanel(native) || Is(App, "isActive"));
    }

    public nint? InUse()
    {
        var front = Send(Send(Class("NSWorkspace"), "sharedWorkspace"), "frontmostApplication");
        var process = front == 0 ? 0 : (int)Send(front, "processIdentifier");
        return process == Environment.ProcessId ? 0 : process;
    }

    // A panel's keyboard goes back by itself; only a click that made keypaste the active app leaves it there.
    public void GiveBack(nint earlier)
    {
        if (earlier == 0 || !Is(App, "isActive") || Send(Class("NSRunningApplication"), "runningApplicationWithProcessIdentifier:", earlier) is not (not 0 and var app))
        {
            return;
        }

        // From macOS 14 an app is let forward by the one it follows.
        if ((byte)Send(App, "respondsToSelector:", Selector("yieldActivationToApplication:")) != 0)
        {
            _ = Send(App, "yieldActivationToApplication:", app);
        }

        _ = Send(app, "activateWithOptions:", _ignoringOtherApps);
    }

    // Asked as the first card is made, by when Avalonia has loaded its library.
    private static bool CanMakePanels()
    {
        var (window, panel) = (Class("AvnWindow"), Class("AvnPanel"));

        if (window == 0 || panel == 0 || MethodOf(window, Selector(_start)) == 0 || MethodOf(panel, Selector(_start)) == 0)
        {
            return false;
        }

        // Built here, so a class macOS refuses is found before the allocation macOS calls, which nothing may be thrown from.
        if (CardPanel() == 0)
        {
            return false;
        }

        // Adding it again changes nothing.
        _ = AddMethod(ClassOf(window), Selector("allocWithZone:"), Marshal.GetFunctionPointerForDelegate(_allocate), "@@:^v");
        return true;
    }

    /// <summary>
    /// Avalonia's panel, answering that it is Avalonia's window too: Avalonia lists a window's parts to a screen reader, and finds the one under
    /// the pointer for it, only where the window says so, and asks it for nothing its panel lacks. Zero when macOS refuses the class.
    /// </summary>
    internal static nint CardPanel()
    {
        if (Class(_cardPanel) is var made and not 0)
        {
            return made;
        }

        var panel = AllocateClass(Class("AvnPanel"), _cardPanel, 0);

        if (panel == 0)
        {
            return 0;
        }

        _ = AddMethod(panel, Selector("isKindOfClass:"), Marshal.GetFunctionPointerForDelegate(_isKindOf), "B@:#");
        RegisterClass(panel);
        return panel;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte IsKindOf(nint instance, nint selector, nint kind);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint AllocateWithZone(nint type, nint selector, nint zone);

    /// <summary>Whether macOS made <paramref name="card"/> a window that can take the keyboard without its app coming forward.</summary>
    internal static bool CanTakeKeyboard(Window card) => IsPanel(WindowOf(card));

    internal static bool IsPanel(nint window) => window != 0 && (byte)Send(window, "isKindOfClass:", Class("NSPanel")) != 0;

    private static nint WindowOf(Window card) => (card.TryGetPlatformHandle() as IMacOSTopLevelPlatformHandle)?.NSWindow ?? 0;

    private static nint App => Send(Class("NSApplication"), "sharedApplication");

    private static bool Is(nint receiver, string question) => (byte)Send(receiver, question) != 0;

    private static nint Send(nint receiver, string message) => Send(receiver, Selector(message));

    private static nint Send(nint receiver, string message, nint argument) => Send(receiver, Selector(message), argument);

    [DllImport(_objc, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Class(string name);

    [DllImport(_objc, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Selector(string name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(_objc, EntryPoint = "object_getClass")]
    private static extern nint ClassOf(nint instance);

    [DllImport(_objc, EntryPoint = "class_getSuperclass")]
    private static extern nint Superclass(nint type);

    [DllImport(_objc, EntryPoint = "objc_allocateClassPair", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint AllocateClass(nint superclass, string name, nuint extraBytes);

    [DllImport(_objc, EntryPoint = "objc_registerClassPair")]
    private static extern void RegisterClass(nint type);

    [DllImport(_objc, EntryPoint = "class_addMethod", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool AddMethod(nint type, nint selector, nint implementation, string types);

    [DllImport(_objc, EntryPoint = "class_getInstanceMethod")]
    private static extern nint MethodOf(nint type, nint selector);

    [DllImport(_objc, EntryPoint = "class_createInstance")]
    private static extern nint NewInstance(nint type, nuint extraBytes);
}
