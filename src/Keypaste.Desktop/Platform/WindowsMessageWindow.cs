using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Desktop.Platform;

/// <summary>A window nobody sees, for the messages Windows sends only to a window.</summary>
/// <remarks>Made on the UI thread, whose message loop Avalonia runs, so its messages arrive there.</remarks>
[SupportedOSPlatform("windows")]
internal sealed class WindowsMessageWindow : IDisposable
{
    private static readonly IntPtr _messageOnly = new(-3);
    private static int _classes;

    private readonly Func<uint, nint, bool> _took;

    // Held here so the collector leaves it alone while Windows holds its function pointer.
    private readonly WindowProcedure _procedure;
    private IntPtr _className;

    private WindowsMessageWindow(Func<uint, nint, bool> took)
    {
        _took = took;
        _procedure = OnMessage;
    }

    internal IntPtr Handle { get; private set; }

    /// <summary>Makes one.</summary>
    /// <param name="hearsBroadcasts">Whether it hears what Windows tells every top-level window; a message-only window hears only what is sent to it.</param>
    /// <param name="took">Told each message and its first parameter; true when that was all to do for it.</param>
    /// <returns>The window, or null when Windows made none.</returns>
    internal static WindowsMessageWindow? TryMake(bool hearsBroadcasts, Func<uint, nint, bool> took)
    {
        ArgumentNullException.ThrowIfNull(took);

        var window = new WindowsMessageWindow(took);

        if (window.TryRegister(hearsBroadcasts ? IntPtr.Zero : _messageOnly))
        {
            return window;
        }

        window.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            _ = DestroyWindow(Handle);
            Handle = IntPtr.Zero;
        }

        if (_className != IntPtr.Zero)
        {
            _ = UnregisterClassW(_className, GetModuleHandleW(IntPtr.Zero));
            Marshal.FreeHGlobal(_className);
            _className = IntPtr.Zero;
        }
    }

    // Each instance has a class of its own, since a class's window procedure is fixed when it is registered.
    private bool TryRegister(IntPtr parent)
    {
        var module = GetModuleHandleW(IntPtr.Zero);
        _className = Marshal.StringToHGlobalUni(string.Create(CultureInfo.InvariantCulture, $"keypaste.messages.{Environment.ProcessId}.{Interlocked.Increment(ref _classes)}"));

        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(),
            Procedure = Marshal.GetFunctionPointerForDelegate(_procedure),
            Instance = module,
            ClassName = _className,
        };

        if (RegisterClassExW(ref windowClass) != 0)
        {
            Handle = CreateWindowExW(0, _className, IntPtr.Zero, 0, 0, 0, 0, 0, parent, IntPtr.Zero, module, IntPtr.Zero);
        }

        return Handle != IntPtr.Zero;
    }

    private IntPtr OnMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam) =>
        _took(message, wParam) ? IntPtr.Zero : DefWindowProcW(window, message, wParam, lParam);

    private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public IntPtr Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public IntPtr MenuName;
        public IntPtr ClassName;
        public IntPtr SmallIcon;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClass windowClass);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(IntPtr className, IntPtr instance);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint extendedStyle, IntPtr className, IntPtr windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(IntPtr moduleName);
}
