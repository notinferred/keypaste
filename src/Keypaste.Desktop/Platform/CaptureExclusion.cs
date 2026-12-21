using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Preferences;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Asks Windows to leave keypaste windows out of captures that honor <c>WDA_EXCLUDEFROMCAPTURE</c>.
/// </summary>
/// <remarks>
/// <para>
/// Windows accepts the request per top-level window. A popup can have its own window or draw inside another one.
/// Each window gets the request as it becomes visible. Windows can refuse it, and even success cannot guarantee that every frame is hidden.
/// </para>
/// <para>
/// Offered only on Windows 10 version 2004 and later. Earlier Windows versions substitute a blank window in supported captures.
/// </para>
/// </remarks>
internal sealed class CaptureExclusion : IDisposable
{
    private const uint _shown = 0x00;
    private const uint _leftOut = 0x11;

    private static readonly Version _firstVersion = new(10, 0, 19041);

    private readonly DesktopPreferences _preferences;
    private readonly Func<TopLevel, bool, bool> _exclude;
    private readonly Action<bool?> _report;
    private readonly HashSet<WindowBase> _windows = [];
    private readonly HashSet<WindowBase> _refused = [];
    private readonly IDisposable _watch;
    private bool _leftOutNow;

    /// <summary>Follows every window keypaste shows from now on, applying the setting <paramref name="preferences"/> holds.</summary>
    /// <param name="preferences">Where the setting is read, and changes are heard.</param>
    /// <param name="exclude">Requests a change to one window's capture setting and returns whether it succeeded.</param>
    /// <param name="report">Reports the refused setting, or null once no refusal remains.</param>
    internal CaptureExclusion(DesktopPreferences preferences, Func<TopLevel, bool, bool> exclude, Action<bool?> report)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(exclude);
        ArgumentNullException.ThrowIfNull(report);

        _preferences = preferences;
        _exclude = exclude;
        _report = report;
        _leftOutNow = preferences.HidesFromCapture;
        _watch = Visual.IsVisibleProperty.Changed.AddClassHandler<WindowBase>(OnVisibleChanged);
        _preferences.Changed += OnPreferencesChanged;
    }

    /// <summary>Whether this system offers the setting: Windows 10 version 2004 or later.</summary>
    [SupportedOSPlatformGuard("windows10.0.19041")]
    internal static bool IsOffered { get; } = OfferedOn(OperatingSystem.IsWindows(), Environment.OSVersion.Version);

    /// <summary>The windows followed now, each until it closes.</summary>
    internal IReadOnlyCollection<WindowBase> Windows => _windows;

    /// <summary>Whether a system offers the setting, by whether it is Windows and its version.</summary>
    internal static bool OfferedOn(bool windows, Version version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return windows && version >= _firstVersion;
    }

    /// <summary>Asks Windows to change one window's display affinity and reports a refusal on standard error.</summary>
    internal static bool OnWindows(TopLevel window, bool leftOut)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: not 0 } handle || !IsOffered)
        {
            Console.Error.WriteLine("keypaste: no Windows handle available for the screen capture setting.");
            return false;
        }

        if (SetAffinity(handle.Handle, leftOut))
        {
            return true;
        }

        Console.Error.WriteLine($"keypaste: Windows did not {(leftOut ? "leave a window out of" : "let a window back into")} screen captures: error {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}");
        return false;
    }

    /// <summary>Sets one window's display affinity.</summary>
    /// <returns>False when Windows refused.</returns>
    [SupportedOSPlatform("windows10.0.19041")]
    internal static bool SetAffinity(nint window, bool leftOut) => SetWindowDisplayAffinity(window, leftOut ? _leftOut : _shown);

    /// <inheritdoc/>
    public void Dispose()
    {
        _watch.Dispose();
        _preferences.Changed -= OnPreferencesChanged;

        foreach (var window in _windows)
        {
            window.Closed -= OnClosed;
        }

        _windows.Clear();
        if (_refused.Count > 0)
        {
            _refused.Clear();
            _report(null);
        }
    }

    private void OnVisibleChanged(WindowBase window, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.NewValue is not true)
        {
            return;
        }

        // Hidden windows still receive preference changes. Retry a refused request when the window shows again.
        var first = _windows.Add(window);
        if (first)
        {
            window.Closed += OnClosed;
        }

        if ((first && _leftOutNow) || _refused.Contains(window))
        {
            Apply(window);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (sender is WindowBase window && _windows.Remove(window))
        {
            window.Closed -= OnClosed;
            ClearRefusal(window);
        }
    }

    private void Apply(WindowBase window)
    {
        if (_exclude(window, _leftOutNow))
        {
            ClearRefusal(window);
            return;
        }

        _refused.Add(window);
        _report(_leftOutNow);
    }

    private void ClearRefusal(WindowBase window)
    {
        if (_refused.Remove(window) && _refused.Count == 0)
        {
            _report(null);
        }
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        // Every preference saved raises this; only a change of this one reaches the windows.
        if (_preferences.HidesFromCapture == _leftOutNow)
        {
            return;
        }

        _leftOutNow = _preferences.HidesFromCapture;

        foreach (var window in _windows.ToArray())
        {
            Apply(window);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);
}
