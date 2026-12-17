using Avalonia;

namespace Keypaste.Desktop.Views;

/// <summary>
/// The main window's frame: a 44 px title bar the app draws itself, holding the search centred, New and Lock, over three panes, the sidebar,
/// the list and the item pane. The platform's own window controls stay: the traffic lights at the left on macOS, the caption buttons at the right on
/// Windows and Linux, where New and Lock move to the left and the ≡ app menu sits before the controls. Each value matches its token in Tokens.axaml.
/// </summary>
internal static class WindowChrome
{
    /// <summary>The system whose title bar the window draws: the one it runs on, or the one a drawing of another system's window names.</summary>
    internal static TitleBarSystem System { get; set; } = OperatingSystem.IsMacOS() ? TitleBarSystem.MacOS : OperatingSystem.IsWindows() ? TitleBarSystem.Windows : TitleBarSystem.Linux;

    /// <summary>The title bar's height, <c>KpBarHeight</c>.</summary>
    public const double TitleBarHeight = 44;

    /// <summary>The size the window opens at with nothing kept, <c>KpWindowWidth</c> by <c>KpWindowHeight</c>.</summary>
    public const double DefaultWidth = 1280;

    /// <inheritdoc cref="DefaultWidth"/>
    public const double DefaultHeight = 800;

    /// <summary>The smallest the window goes: half of a common laptop's screen wide, so two windows sit side by side.</summary>
    public const double MinimumWidth = 720;

    /// <inheritdoc cref="MinimumWidth"/>
    public const double MinimumHeight = 520;

    /// <summary>The sidebar's width, <c>KpSideWidth</c>.</summary>
    public const double SidebarWidth = 244;

    /// <summary>The list pane's width, <c>KpListWidth</c>.</summary>
    public const double ListWidth = 320;

    /// <summary>The least the item pane shrinks to before the sidebar folds, <c>KpItemPaneMinWidth</c>.</summary>
    public const double ItemPaneLeast = 520;

    /// <summary>The icon rail's width, which the sidebar folds to, <c>KpRailWidth</c>.</summary>
    public const double RailWidth = 56;

    /// <summary>Under this width the sidebar folds to the icon rail, its counts hidden, <c>KpNarrowRail</c>.</summary>
    public const double RailBelow = 1100;

    /// <summary>Under this width the list and the item pane stack, an opened item taking the list's place with a back arrow, <c>KpNarrowStack</c>.</summary>
    public const double StackBelow = 860;

    /// <summary>The least the item pane keeps beside the list over the rail, so the two stack exactly under <see cref="StackBelow"/>.</summary>
    public const double ItemPaneLeastBesideRail = StackBelow - RailWidth - ListWidth;

    /// <summary>The search field's width, centred in the title bar, <c>KpSearchWidth</c>.</summary>
    public const double SearchWidth = 360;

    /// <summary>How far left of the window's centre the search sits on macOS, as the design draws it beside the traffic lights.</summary>
    public const double MacSearchShift = 60;

    /// <summary>The 4 the search's frame keeps round its field on each side, for its focus ring.</summary>
    public const double SearchRingInset = 4;

    /// <summary>The title bar's side padding, <c>KpBarPad</c>.</summary>
    public const double BarPad = 16;

    /// <summary>Under this width the content is as tight as it is beside the rail: the log's table needs 744 to reach its Result, with a margin for a longer word.</summary>
    public const double ContentTightBelow = 768;

    /// <summary>Where notices and toasts sit: at the window's foot, over the content, clear of its edges.</summary>
    public static Thickness NoticeMargin { get; } = new(20, TitleBarHeight + 6, 20, 16);

    /// <summary>Whether New and Lock sit at the title bar's left, as on Windows and Linux, rather than at its right, as on macOS.</summary>
    public static bool ActionsAtStart => System != TitleBarSystem.MacOS;

    /// <summary>Whether New and Lock sit at the title bar's right, as on macOS.</summary>
    public static bool ActionsAtEnd => System == TitleBarSystem.MacOS;

    /// <summary>Room the title bar's content leaves at its right for the ≡ app menu and the window controls the platform draws, which no zoom scales.</summary>
    /// <remarks>
    /// macOS needs none: its traffic lights sit at the left.
    /// Windows' three caption buttons are 46 px each; Linux's three GNOME-style circles are 22 px with 8 px between them and the edge.
    /// The ≡ button takes 36 more in both.
    /// </remarks>
    public static Thickness CaptionInset(double zoom) =>
        System == TitleBarSystem.MacOS ? default : new Thickness(0, 0, (CaptionButtonsWidth / zoom) + MenuButtonWidth, 0);

    /// <summary>The width the platform's window controls take at the title bar's right: none on macOS.</summary>
    public static double CaptionButtonsWidth => CaptionButtonsWidthFor(System);

    /// <summary>The width <paramref name="system"/>'s window controls take: three 46 px buttons on Windows, three 22 px circles 8 apart on Linux.</summary>
    public static double CaptionButtonsWidthFor(TitleBarSystem system) => system switch
    {
        TitleBarSystem.Windows => 3 * 46,
        TitleBarSystem.Linux => (3 * 22) + (3 * 8) + 8,
        _ => 0,
    };

    /// <summary>Where the ≡ app menu's button sits: at the title bar's right, just before the window controls.</summary>
    public static Thickness MenuButtonMargin => new(0, 0, CaptionButtonsWidth + 4, 0);

    /// <summary>The ≡ app menu's button and the gap after it, on Windows and Linux.</summary>
    public const double MenuButtonWidth = 40;

    /// <summary>The title bar's room at its left before its first control: the traffic lights' on macOS, which no zoom scales, and the bar's padding elsewhere.</summary>
    public static double LeadingInset(double zoom) => System == TitleBarSystem.MacOS ? 80 / zoom : BarPad;
}

/// <summary>The three title bars the window draws, one for each system.</summary>
internal enum TitleBarSystem
{
    MacOS,
    Windows,
    Linux,
}
