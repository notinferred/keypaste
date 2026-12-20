using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Preferences;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Hide keypaste from screen capture: while it is on, every keypaste window is left out of the system's own screen captures,
/// recordings and shared screens, through Windows's <c>SetWindowDisplayAffinity</c> with <c>WDA_EXCLUDEFROMCAPTURE</c>.
/// </summary>
/// <remarks>
/// <para>
/// Windows applies it to one top-level window at a time, and each menu, popover, list and card keypaste opens is a top-level window
/// of its own, so every window is followed as it shows, not the main window alone. A window is given it as it is made visible, before
/// the system shows it, so no frame of it is captured first.
/// </para>
/// <para>
/// Offered from Windows 10 version 2004 only: on the versions before it, the same call shows the window to a capture as an empty box
/// rather than leaving it out. macOS and Linux have no way to leave a window out of the system's captures, so there it isn't offered.
/// </para>
/// </remarks>
internal sealed class CaptureExclusion : IDisposable
{
    private const uint _shown = 0x00;
    private const uint _leftOut = 0x11;

    private static readonly Version _firstVersion = new(10, 0, 19041);

    private readonly DesktopPreferences _preferences;
    private readonly Action<TopLevel, bool> _exclude;
    private readonly HashSet<WindowBase> _windows = [];
    private readonly IDisposable _watch;
    private bool _leftOutNow;

    /// <summary>Follows every window keypaste shows from now on, applying the setting <paramref name="preferences"/> holds.</summary>
    /// <param name="preferences">Where the setting is read, and changes are heard.</param>
    /// <param name="exclude">Leaves a window out of captures or lets it back in.</param>
    internal CaptureExclusion(DesktopPreferences preferences, Action<TopLevel, bool> exclude)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(exclude);

        _preferences = preferences;
        _exclude = exclude;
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

    /// <summary>Leaves a window out of Windows's own captures, or lets it back in, saying so on standard error when Windows refuses.</summary>
    [SupportedOSPlatform("windows10.0.19041")]
    internal static void OnWindows(TopLevel window, bool leftOut)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle && !SetAffinity(handle.Handle, leftOut))
        {
            Console.Error.WriteLine($"keypaste: Windows did not {(leftOut ? "leave a window out of" : "let a window back into")} screen captures: error {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}");
        }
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
    }

    private void OnVisibleChanged(WindowBase window, AvaloniaPropertyChangedEventArgs change)
    {
        // A window hidden, as the main one is into the tray, stays followed: a change made meanwhile must reach it before it shows again.
        if (change.NewValue is not true || !_windows.Add(window))
        {
            return;
        }

        window.Closed += OnClosed;

        if (_leftOutNow)
        {
            _exclude(window, true);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (sender is WindowBase window && _windows.Remove(window))
        {
            window.Closed -= OnClosed;
        }
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        // Every preference saved raises this; only a change of this one reaches the windows.
        if (_preferences.HidesFromCapture == _leftOutNow)
        {
            return;
        }

        _leftOutNow = !_leftOutNow;

        foreach (var window in _windows)
        {
            _exclude(window, _leftOutNow);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);
}
