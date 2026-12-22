using Avalonia;
using Keypaste.Desktop.Theme.Controls;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>
/// The main window's frame: a 44 px title bar the app draws itself, holding the search centred, New and Lock, over three panes, the sidebar,
/// the list and the item pane. The platform's own window controls stay: the traffic lights at the left on macOS, the caption buttons at the right on
/// Windows and Linux, where New and Lock move to the left and the ≡ app menu sits before the controls. Its sizes are tokens in Tokens.axaml.
/// </summary>
internal static class WindowChrome
{
    /// <summary>The system whose title bar the window draws: the one it runs on, or the one a drawing of another system's window names.</summary>
    internal static TitleBarSystem System { get; set; } = OperatingSystem.IsMacOS() ? TitleBarSystem.MacOS : OperatingSystem.IsWindows() ? TitleBarSystem.Windows : TitleBarSystem.Linux;

    /// <summary>The title bar's height.</summary>
    public static double TitleBarHeight => Token.Of<double>("KpBarHeight");

    /// <summary>The size the window opens at with nothing kept.</summary>
    public static double DefaultWidth => Token.Of<double>("KpWindowWidth");

    /// <inheritdoc cref="DefaultWidth"/>
    public static double DefaultHeight => Token.Of<double>("KpWindowHeight");

    /// <summary>The smallest the window goes: half of a common laptop's screen wide, so two windows sit side by side.</summary>
    public static double MinimumWidth => Token.Of<double>("KpWindowMinWidth");

    /// <inheritdoc cref="MinimumWidth"/>
    public static double MinimumHeight => Token.Of<double>("KpWindowMinHeight");

    /// <summary>The sidebar's full width.</summary>
    public static double SidebarWidth => Token.Of<double>("KpSideWidth");

    /// <summary>The list pane's full width.</summary>
    public static double ListWidth => Token.Of<double>("KpListWidth");

    /// <summary>The item pane's minimum beside the labelled sidebar.</summary>
    public static double ItemPaneLeast => Token.Of<double>("KpItemPaneMinWidth");

    /// <summary>The icon rail's width, which the sidebar folds to.</summary>
    public static double RailWidth => Token.Of<double>("KpRailWidth");

    /// <summary>Under this width the sidebar folds to the icon rail, its counts hidden.</summary>
    public static double RailBelow => Token.Of<double>("KpNarrowRail");

    /// <summary>Under this width the list and the item pane stack, an opened item taking the list's place with a back arrow.</summary>
    public static double StackBelow => Token.Of<double>("KpNarrowStack");

    /// <summary>The least the item pane keeps beside the list over the rail, so the two stack exactly under <see cref="StackBelow"/>.</summary>
    public static double ItemPaneLeastBesideRail => StackBelow - RailWidth - ListWidth;

    /// <summary>The search field's width, centred on the window.</summary>
    public static double SearchWidth => Token.Of<double>("KpSearchWidth");

    /// <summary>The room the search's frame keeps round its field on each side, for its focus ring.</summary>
    public static double SearchRingInset => Token.Of<Thickness>("KpSearchRingRoom").Left;

    /// <summary>The title bar's side padding.</summary>
    public static double BarPad => Token.Of<double>("KpBarPad");

    /// <summary>Under this width the content is as tight as it is beside the rail.</summary>
    public static double ContentTightBelow => Token.Of<double>("KpContentTightBelow");

    /// <summary>Where notices and toasts sit: at the window's foot, over the content, clear of its edges.</summary>
    public static Thickness NoticeMargin => Token.Of<Thickness>("KpNoticeMargin") + new Thickness(0, TitleBarHeight, 0, 0);

    /// <summary>Whether New and Lock sit at the title bar's left, as on Windows and Linux, rather than at its right, as on macOS.</summary>
    public static bool ActionsAtStart => System != TitleBarSystem.MacOS;

    /// <summary>Whether New and Lock sit at the title bar's right, as on macOS.</summary>
    public static bool ActionsAtEnd => System == TitleBarSystem.MacOS;

    /// <summary>Room the title bar's content leaves at its right for the ≡ app menu and the window controls the platform draws, which no zoom scales.</summary>
    /// <remarks>macOS needs none: its traffic lights sit at the left.</remarks>
    public static Thickness CaptionInset(double zoom) =>
        System == TitleBarSystem.MacOS ? default : new Thickness(0, 0, (CaptionButtonsWidth / zoom) + MenuButtonWidth, 0);

    /// <summary>The width the platform's window controls take at the title bar's right: none on macOS.</summary>
    public static double CaptionButtonsWidth => CaptionButtonsWidthFor(System);

    /// <summary>The width <paramref name="system"/>'s window controls take: three buttons on Windows, three circles with a gap beside each and before the first on Linux.</summary>
    public static double CaptionButtonsWidthFor(TitleBarSystem system) => system switch
    {
        TitleBarSystem.Windows => 3 * Token.Of<double>("KpWindowsCaptionWidth"),
        TitleBarSystem.Linux => (3 * LinuxCaptionButtons.Size) + (4 * LinuxCaptionButtons.Gap),
        _ => 0,
    };

    /// <summary>Where the ≡ app menu's button sits: at the title bar's right, just before the window controls.</summary>
    public static Thickness MenuButtonMargin => new(0, 0, CaptionButtonsWidth + Token.Of<double>("KpAppMenuGap"), 0);

    /// <summary>The ≡ app menu's button and the gap after it, on Windows and Linux.</summary>
    public static double MenuButtonWidth => Token.Of<double>("KpAppMenuRoom");

    /// <summary>The title bar's room at its left before its first control: the traffic lights' on macOS, which no zoom scales, and the bar's padding elsewhere.</summary>
    public static double LeadingInset(double zoom) => System == TitleBarSystem.MacOS ? Token.Of<double>("KpTrafficLightsRoom") / zoom : BarPad;
}
