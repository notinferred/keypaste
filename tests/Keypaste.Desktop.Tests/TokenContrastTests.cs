using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The design's colours read on the grounds they sit on: text at 4.5:1, and the accent and the focus ring at 3:1. A translucent ground
/// is measured over the window.
/// </summary>
[Trait("Level", "UI")]
public sealed class TokenContrastTests
{
    private const double _text = 4.5;
    private const double _edge = 3;
    private const double _visibleChange = 1.3;

    // White on the accent is the design's primary button, at 3:1.
    private const double _onAccent = 3;
    private const string _countTagInk = "KpCountTagInk";

    private static readonly string[] _grounds =
        ["KpWindow", "KpPage", "KpSurface", "KpPaneSide", "KpPaneList", "KpPaneItem", "KpFillHover", "KpFillControl", "KpFillTable", "KpSel", "KpBgPanel"];

    private static readonly string[] _accentFills = ["KpAccent", "KpAccentHover", "KpAccentPress"];

    /// <summary>The Fluent theme's copies of the control edge, at rest and under the pointer, which stock fields and choices draw.</summary>
    private static readonly (string AtRest, string PointerOver)[] _controlEdges =
    [
        ("TextControlBorderBrush", "TextControlBorderBrushPointerOver"),
        ("ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver"),
        ("CalendarDatePickerBorderBrush", "CalendarDatePickerBorderBrushPointerOver"),
        ("CheckBoxCheckBackgroundStrokeUnchecked", "CheckBoxCheckBackgroundStrokeUncheckedPointerOver"),
        ("RadioButtonOuterEllipseStroke", "RadioButtonOuterEllipseStrokePointerOver"),
        ("ToggleSwitchStrokeOff", "ToggleSwitchStrokeOffPointerOver"),
    ];

    /// <summary>Text, measured on every ground.</summary>
    private static readonly string[] _textTokens =
    [
        "KpInk", "KpText2", "KpMuted", "KpDim", "KpAccentText", "KpAgent", "KpDanger", "KpSuccess", "KpWarn",
        "KpInfo", "KpOnMatch", "KpRevealDigit", "KpRevealSymbol", "TextControlPlaceholderForeground",
    ];

    /// <summary>Hairlines, rings and edges: quiet, where WCAG 1.4.11 exempts the decorative ones.</summary>
    private static readonly string[] _edgeTokens =
    [
        "KpLine", "KpRingSurface", "KpAgentLine", "KpWarnLine", "KpCheckboxRing", "KpSwitchOff", "KpBorderControl", "KpBorderStrong", "KpBorderSearch",
        .. _controlEdges.Select(edge => edge.AtRest),
    ];

    /// <summary>The accent as a ring or a mark, which reads at 3:1.</summary>
    private static readonly string[] _focusTokens = ["KpAccent", "TextControlBorderBrushFocused", "SystemControlFocusVisualPrimaryBrush"];

    /// <summary>Disabled text, which WCAG 1.4.3 exempts; dim, which disabled text takes, reads as text too, since labels and counts are set in it.</summary>
    private static readonly string[] _disabledTokens = ["TextControlForegroundDisabled", "ButtonForegroundDisabled"];

    /// <summary>Grounds, tints and marks, which nothing is measured against this table for: a ground is measured from the other side.</summary>
    private static readonly HashSet<string> _notTextOrEdge =
    [
        .. _grounds, "KpOnAccent", "KpAccentHover", "KpAccentPress", "KpAgentTint", "KpAgentTintStrong", "KpDangerTint", "KpDangerTintHover",
        "KpDangerTintPressed", "KpWarnTint", "KpSuccessTint", "KpScrim", "KpTimerAgent", "KpTimerPlain", "KpProgressTrack", "KpSpinnerRing",
        "KpSkeleton", "KpCommandChip", "KpDropDim", "KpDropTarget", "KpDropTargetLine", "KpSettingWordLine", "KpShareOptionRing",
        "KpShareOptionFill", "KpBgActiveHover", "KpBgRaised", "KpBgSearch", "KpBgSearchHover", "KpBgSearchFocused", "KpMatch",
    ];

    public static TheoryData<string, string> TextPairs()
    {
        var data = new TheoryData<string, string>();

        foreach (var token in _textTokens)
        {
            foreach (var ground in _grounds)
            {
                data.Add(token, ground);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TextPairs))]
    public Task Text_reads_on_every_ground(string token, string ground) => HeadlessSession.On(() =>
        AssertReads(Colour(token), Colour(ground), _text, $"{token} on {ground}"));

    [Fact]
    public Task A_vault_access_change_keeps_both_actions_readable_on_the_tinted_confirmation() => HeadlessSession.On(() =>
    {
        var table = Over(TokenColour("KpFillTable"), Colour("KpPaneItem"));
        var tint = TokenColour("KpDangerTint");
        var form = Over(tint, table);
        AssertReads(Colour("KpMuted"), form, _text, "Cancel on the confirmation");
        AssertReads(Colour("KpDanger"), Over(tint, form), _text, "Change access on the confirmation");
    });

    [Fact]
    public Task Text_on_the_accent_reads() => HeadlessSession.On(() =>
    {
        foreach (var fill in _accentFills)
        {
            AssertReads(Colour("KpOnAccent"), Colour(fill), _onAccent, $"KpOnAccent on {fill}");
        }

        AssertReads(Colour(_countTagInk), Colour("KpAccent"), _text, $"{_countTagInk} on KpAccent");
    });

    [Fact]
    public Task The_focus_ring_and_the_accent_read_on_every_ground() => HeadlessSession.On(() =>
    {
        foreach (var token in _focusTokens)
        {
            foreach (var ground in _grounds)
            {
                AssertReads(Colour(token), Colour(ground), _edge, $"{token} on {ground}");
            }
        }
    });

    [Fact]
    public Task A_control_edge_is_the_control_token_and_changes_under_the_pointer() => HeadlessSession.On(() =>
    {
        foreach (var (rest, pointerOver) in _controlEdges)
        {
            Assert.Equal(Colour("KpBorderControl"), Colour(rest));

            var change = Contrast(Colour(rest), Colour(pointerOver));
            Assert.True(change >= _visibleChange, $"{pointerOver} is only {change:F2}:1 from {rest}");
        }
    });

    [Fact]
    public Task Every_brush_in_the_tokens_is_measured_or_exempt_or_named_as_a_ground() => HeadlessSession.On(() =>
    {
        var tokens = Assert.IsType<ResourceDictionary>(AvaloniaXamlLoader.Load(new Uri("avares://keypaste-app/Theme/Tokens/Tokens.axaml")));
        var keys = tokens.Where(pair => pair.Value is SolidColorBrush).Select(pair => (string)pair.Key).ToList();

        foreach (var palette in tokens.ThemeDictionaries.Values.OfType<ResourceDictionary>())
        {
            keys.AddRange(palette.Where(pair => pair.Value is SolidColorBrush).Select(pair => (string)pair.Key));
        }

        var measured = _textTokens.Append(_countTagInk).Concat(_edgeTokens).Concat(_focusTokens).Concat(_disabledTokens).ToHashSet();
        var unmeasured = keys.Distinct().Where(key => !measured.Contains(key) && !_notTextOrEdge.Contains(key)).ToList();
        Assert.True(unmeasured.Count == 0, string.Join(", ", unmeasured));
    });

    /// <summary>Fluent's disabled text and its scroll bar thumb under the pointer take dim itself, so they follow it wherever dim changes.</summary>
    [Theory]
    [InlineData("TextControlForegroundDisabled")]
    [InlineData("ButtonForegroundDisabled")]
    [InlineData("ComboBoxForegroundDisabled")]
    [InlineData("ScrollBarThumbFillPointerOver")]
    [InlineData("ScrollBarThumbFillPressed")]
    public Task Fluents_copies_of_dim_are_dim(string key) => HeadlessSession.On(() =>
    {
        Assert.Equal(Colour("KpDim"), Colour(key));
        Assert.Equal(Color.Parse("#788495"), Colour("KpDim"));
    });

    [Fact]
    public Task The_tokens_hold_dark_alone() => HeadlessSession.On(() =>
    {
        var tokens = Assert.IsType<ResourceDictionary>(AvaloniaXamlLoader.Load(new Uri("avares://keypaste-app/Theme/Tokens/Tokens.axaml")));

        Assert.Equal([ThemeVariant.Dark.Key], tokens.ThemeDictionaries.Keys.Select(variant => variant.Key));
    });

    private static void AssertReads(Color token, Color ground, double minimum, string what)
    {
        var ratio = Contrast(token, ground);
        Assert.True(ratio >= minimum, $"{what} is {ratio:F2}:1, under {minimum}:1");
    }

    /// <summary>A resource's colour as it draws over the window, so a translucent one is measured as it shows.</summary>
    private static Color Colour(string key) => Over(TokenColour(key), TokenColour("KpWindow"));

    private static Color TokenColour(string key)
    {
        Assert.True(Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value), $"{key} is not a Dark resource");
        return Assert.IsType<SolidColorBrush>(value).Color;
    }

    private static Color Over(Color tint, Color ground)
    {
        var alpha = tint.A / 255d;
        byte Mix(byte over, byte under) => (byte)Math.Round((over * alpha) + (under * (1 - alpha)));
        return Color.FromRgb(Mix(tint.R, ground.R), Mix(tint.G, ground.G), Mix(tint.B, ground.B));
    }

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color colour)
    {
        static double Linear(byte channel)
        {
            var c = channel / 255d;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(colour.R)) + (0.7152 * Linear(colour.G)) + (0.0722 * Linear(colour.B));
    }
}
