using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop;

/// <summary>
/// The icon in the macOS menu bar or the Windows and Linux tray, and its menu as DESIGN draws it: a status row saying what is
/// unlocked and how many requests wait for an answer, then Open keypaste, Generate password and Lock, then Settings…, then Quit keypaste.
/// While requests wait the icon carries their number, and its tooltip says it; neither ever names one.
/// </summary>
internal sealed class AppTray : IDisposable
{
    internal const string OpenHeader = "Open keypaste";
    internal const string GenerateHeader = "Generate password";
    internal const string LockHeader = "Lock";
    internal const string SettingsHeader = "Settings\u2026";
    internal const string QuitHeader = "Quit keypaste";

    /// <summary>The Dock menu's Search…, which the tray menu no longer carries.</summary>
    internal const string SearchHeader = "Search\u2026";

    private readonly Application _application;
    private readonly Func<bool> _canLock;
    private readonly Func<bool> _canGenerate;
    private readonly Func<string> _status;
    private readonly Func<int> _waiting;
    private readonly NativeMenuItem _state;
    private readonly NativeMenuItem _open;
    private readonly NativeMenuItem _lock;
    private readonly NativeMenuItem _generate;
    private TrayIcon? _icon;
    private bool _darkInk;
    private int _shown;

    /// <param name="application">The application the icon is listed on.</param>
    /// <param name="open">Brings the window forward.</param>
    /// <param name="generate">Opens the password generator.</param>
    /// <param name="lockNow">Locks every open vault.</param>
    /// <param name="canLock">Whether a vault is open to lock.</param>
    /// <param name="canGenerate">Whether a generated password can be kept, or an unlock asked for first.</param>
    /// <param name="settings">Opens Settings.</param>
    /// <param name="quit">Quits keypaste.</param>
    /// <param name="status">The status row's words: what is unlocked, or that everything is locked.</param>
    /// <param name="waiting">How many requests wait for the person's answer.</param>
    internal AppTray(Application application, Action open, Action generate, Action lockNow, Func<bool> canLock, Func<bool> canGenerate, Action settings, Action quit, Func<string> status, Func<int> waiting)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(generate);
        ArgumentNullException.ThrowIfNull(lockNow);
        ArgumentNullException.ThrowIfNull(canLock);
        ArgumentNullException.ThrowIfNull(canGenerate);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(quit);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(waiting);

        _application = application;
        _canLock = canLock;
        _canGenerate = canGenerate;
        _status = status;
        _waiting = waiting;

        // The shortcuts are the app's own, shown as hints; the menu bar's Command is the Mac's, Control elsewhere.
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        _state = new NativeMenuItem(status()) { IsEnabled = false };
        _open = new NativeMenuItem(OpenHeader) { Command = new RelayCommand(open), Gesture = new KeyGesture(Key.O, command) };
        _generate = new NativeMenuItem(GenerateHeader) { Command = new RelayCommand(generate), Gesture = new KeyGesture(Key.G, command | KeyModifiers.Alt) };
        _lock = new NativeMenuItem(LockHeader) { Command = new RelayCommand(lockNow, canLock), Gesture = new KeyGesture(Key.L, command) };
        var opening = new NativeMenuItem(SettingsHeader) { Command = new RelayCommand(settings), Gesture = new KeyGesture(Key.OemComma, command) };
        var quitting = new NativeMenuItem(QuitHeader) { Command = new RelayCommand(quit), Gesture = new KeyGesture(Key.Q, command) };

        Menu = new NativeMenu();
        Menu.Add(_state);
        Menu.Add(new NativeMenuItemSeparator());
        Menu.Add(_open);
        Menu.Add(_generate);
        Menu.Add(_lock);
        Menu.Add(new NativeMenuItemSeparator());
        Menu.Add(opening);
        Menu.Add(new NativeMenuItemSeparator());
        Menu.Add(quitting);
        Menu.NeedsUpdate += (_, _) => Refresh();
        Refresh();
    }

    internal NativeMenu Menu { get; }

    /// <summary>The status row: the one vault unlocked, how many are, or that every vault is locked.</summary>
    /// <param name="unlocked">The names of the unlocked vaults.</param>
    /// <returns>The row's words.</returns>
    internal static string Status(IReadOnlyList<string> unlocked) => unlocked.Count switch
    {
        0 => "Locked",
        1 => $"{unlocked[0]} unlocked",
        var count => UseText.VaultsUnlocked(count),
    };

    internal bool IsShown => _icon?.IsVisible == true;

    /// <summary>The icon, once it has been shown.</summary>
    internal TrayIcon? Icon => _icon;

    /// <summary>Shows or hides the icon; it is made only when first shown, so a Linux desktop that never opts in never registers one.</summary>
    internal void Show(bool shown)
    {
        if (shown && _icon is null)
        {
            _icon = new TrayIcon
            {
                Icon = Image(),
                ToolTipText = Says(),
                Menu = Menu,
            };

            // The menu bar draws a template image in its own ink, light or dark.
            MacOSProperties.SetIsTemplateIcon(_icon, OperatingSystem.IsMacOS());
            _icon.Clicked += (_, _) => _open.Command?.Press();

            // Since Avalonia 12.1.3 an icon reaches the menu bar or tray only once listed in the application's TrayIcon.Icons.
            if (TrayIcon.GetIcons(_application) is { } icons)
            {
                icons.Add(_icon);
            }
            else
            {
                TrayIcon.SetIcons(_application, new TrayIcons { _icon });
            }
        }

        if (_icon is not null)
        {
            _icon.IsVisible = shown;
        }
    }

    /// <summary>The mark's ink in the tray: dark on a light taskbar or panel, light otherwise; macOS's menu bar inks its own.</summary>
    internal bool DarkInk
    {
        get => _darkInk;
        set
        {
            if (_darkInk == value)
            {
                return;
            }

            _darkInk = value;

            if (_icon is not null)
            {
                _icon.Icon = Image();
            }
        }
    }

    /// <summary>The unboxed mark: a template the menu bar inks on macOS, else the light or dark ink, an ICO of each size on Windows; with the number that waits in its corner, if any.</summary>
    private WindowIcon Image()
    {
        var ink = _darkInk ? "dark" : "light";
        using var image = _shown > 0 ? AppTrayBadge.Image(_darkInk, _shown) : AssetLoader.Open(new Uri(
            OperatingSystem.IsMacOS() ? "avares://keypaste-app/Assets/keypaste-menu-bar.png"
            : OperatingSystem.IsWindows() ? $"avares://keypaste-app/Assets/keypaste-tray-{ink}.ico"
            : $"avares://keypaste-app/Assets/keypaste-tray-{ink}.png"));
#pragma warning disable RS0030 // The app's own tray mark, bundled or drawn here, never bytes from a vault.
        return new WindowIcon(image);
#pragma warning restore RS0030
    }

    // What a pointer resting on the icon sees and a screen reader says of it.
    private string Says() => _shown > 0 ? UseText.TrayWaiting(_shown) : "keypaste";

    /// <summary>Lock is offered only while a vault is open, and Generate password unless the open vault can't keep one; the status row says what is unlocked, and it and the icon how many requests wait.</summary>
    internal void Refresh()
    {
        var waiting = _waiting();
        _lock.IsEnabled = _canLock();
        _generate.IsEnabled = _canGenerate();
        _state.Header = waiting > 0 ? $"{_status()} · {UseText.RequestsWaiting(waiting)}" : _status();

        if (_shown == waiting)
        {
            return;
        }

        _shown = waiting;

        if (_icon is not null)
        {
            _icon.Icon = Image();
            _icon.ToolTipText = Says();
        }
    }

    public void Dispose()
    {
        if (_icon is not null)
        {
            TrayIcon.GetIcons(_application)?.Remove(_icon);
        }

        _icon?.Dispose();
        _icon = null;
    }
}
