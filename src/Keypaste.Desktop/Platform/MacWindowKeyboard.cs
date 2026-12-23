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
/// Avalonia compiles its window twice, on <c>NSWindow</c> and on <c>NSPanel</c>, and creates only the first. The card's becomes the second
/// through the runtime's <c>object_setClass</c>, once both are seen to lay out alike in memory. Where they don't, the card comes up without
/// the keyboard, says so by its box, and takes it at a click, which macOS lets switch apps.
/// </remarks>
internal sealed class MacWindowKeyboard : IWindowKeyboard
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const string _cardPanel = "KeypasteCardPanel";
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

    // Its own answer is always current.
    public bool KeysProveIt => false;

    // A click on the panel leaves the app in use as it is, so there is nothing to read before it.
    public void Show(Window card, Action beforeClickTakesIt)
    {
        ArgumentNullException.ThrowIfNull(card);

        if (WindowOf(card) is var window and not 0 && BecomesPanel(window))
        {
            _ = Send(window, "setHidesOnDeactivate:", 0);
            _ = Send(window, "setCollectionBehavior:", _movesToTheSpaceInUse | _besideFullScreen);
        }

        // Shown active, Avalonia would ask macOS to switch apps.
        card.ShowActivated = false;
        card.Show();
        Take(card);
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

    public nint InUse()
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

    /// <summary>Whether Avalonia's panel can stand in for its window: the same fields, of the same types, at the same places, in the same size.</summary>
    internal static bool LayOutAlike()
    {
        var (window, panel) = (Class("AvnWindow"), Class("AvnPanel"));

        return window != 0 && panel != 0
            && InstanceSize(window) == InstanceSize(panel)
            && InstanceSize(Class("NSWindow")) == InstanceSize(Class("NSPanel"))
            && Fields(window).SequenceEqual(Fields(panel));
    }

    private static List<(string?, string?, nint)> Fields(nint type)
    {
        var fields = CopyFields(type, out var count);

        try
        {
            return [.. Enumerable.Range(0, (int)count)
                .Select(index => Marshal.ReadIntPtr(fields, index * IntPtr.Size))
                .Select(field => (Marshal.PtrToStringUTF8(FieldName(field)), Marshal.PtrToStringUTF8(FieldType(field)), FieldOffset(field)))];
        }
        finally
        {
            Marshal.FreeHGlobal(fields);
        }
    }

    // A window AppKit has put a class of its own on, to observe it, is left as it is.
    private static bool BecomesPanel(nint window)
    {
        if (ClassOf(window) == Class("AvnWindow") && LayOutAlike())
        {
            _ = SetClass(window, CardPanel());
        }

        return IsPanel(window);
    }

    /// <summary>
    /// Avalonia's panel, answering that it is Avalonia's window too: Avalonia lists a window's parts to a screen reader, and finds the one under
    /// the pointer for it, only where the window says so, and asks it for nothing its panel lacks.
    /// </summary>
    internal static nint CardPanel()
    {
        if (Class(_cardPanel) is var made and not 0)
        {
            return made;
        }

        var panel = AllocateClass(Class("AvnPanel"), _cardPanel, 0);
        _ = AddMethod(panel, Selector("isKindOfClass:"), Marshal.GetFunctionPointerForDelegate(_isKindOf), "B@:#");
        RegisterClass(panel);
        return panel;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte IsKindOf(nint instance, nint selector, nint kind);

    private static bool IsPanel(nint window) => window != 0 && (byte)Send(window, "isKindOfClass:", Class("NSPanel")) != 0;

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

    [DllImport(_objc, EntryPoint = "object_setClass")]
    private static extern nint SetClass(nint instance, nint type);

    [DllImport(_objc, EntryPoint = "class_getSuperclass")]
    private static extern nint Superclass(nint type);

    [DllImport(_objc, EntryPoint = "objc_allocateClassPair", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint AllocateClass(nint superclass, string name, nuint extraBytes);

    [DllImport(_objc, EntryPoint = "objc_registerClassPair")]
    private static extern void RegisterClass(nint type);

    [DllImport(_objc, EntryPoint = "class_addMethod", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool AddMethod(nint type, nint selector, nint implementation, string types);

    [DllImport(_objc, EntryPoint = "class_getInstanceSize")]
    private static extern nuint InstanceSize(nint type);

    [DllImport(_objc, EntryPoint = "class_copyIvarList")]
    private static extern nint CopyFields(nint type, out uint count);

    [DllImport(_objc, EntryPoint = "ivar_getName")]
    private static extern nint FieldName(nint field);

    [DllImport(_objc, EntryPoint = "ivar_getTypeEncoding")]
    private static extern nint FieldType(nint field);

    [DllImport(_objc, EntryPoint = "ivar_getOffset")]
    private static extern nint FieldOffset(nint field);
}
