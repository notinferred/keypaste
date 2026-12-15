using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The design's colours read on the grounds they sit on: text at 4.5:1 in dark and 7:1 in dark high contrast, and in high contrast
/// every hairline, ring and control edge at 3:1. High contrast lowers no pair. A translucent ground is measured over the window.
/// </summary>
[Trait("Level", "UI")]
public sealed class TokenContrastTests
{
    private const double _text = 4.5;
    private const double _highText = 7;
    private const double _edge = 3;
    private const double _visibleChange = 1.3;

    // White on the accent is the design's primary button, at 3:1 in dark; high contrast puts the window's colour on a lighter accent.
    private const double _onAccent = 3;

    private static readonly string[] _grounds =
        ["KpWindow", "KpPage", "KpSurface", "KpPaneSide", "KpPaneList", "KpPaneItem", "KpFillHover", "KpFillControl", "KpFillTable", "KpSel", "KpBgPanel"];

    // The grounds a variant does not tint: high contrast makes its fills stronger on purpose, so a selected or hovered row stands out.
    private static readonly string[] _untinted = ["KpWindow", "KpPage", "KpSurface", "KpPaneSide", "KpPaneList", "KpPaneItem"];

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
        "KpInk", "KpText2", "KpMuted", "KpAccentText", "KpAgent", "KpDanger", "KpSuccess", "KpWarn",
        "KpInfo", "KpOnMatch", "KpRevealDigit", "KpRevealSymbol", "TextControlPlaceholderForeground",
    ];

    /// <summary>Hairlines, rings and edges: quiet in dark, where WCAG 1.4.11 exempts the decorative ones, and at 3:1 in high contrast.</summary>
    private static readonly string[] _edgeTokens =
    [
        "KpLine", "KpRingSurface", "KpAgentLine", "KpWarnLine", "KpCheckboxRing", "KpSwitchOff", "KpBorderControl", "KpBorderStrong", "KpBorderSearch",
        .. _controlEdges.Select(edge => edge.AtRest),
    ];

    /// <summary>The accent as a ring or a mark, which reads at 3:1 in both.</summary>
    private static readonly string[] _focusTokens = ["KpAccent", "TextControlBorderBrushFocused", "SystemControlFocusVisualPrimaryBrush"];

    /// <summary>Disabled text, which WCAG 1.4.3 exempts; high contrast still raises it.</summary>
    private static readonly string[] _disabledTokens = ["KpDim", "TextControlForegroundDisabled", "ButtonForegroundDisabled"];

    /// <summary>Grounds, tints and marks, which nothing is measured against this table for: a ground is measured from the other side.</summary>
    private static readonly HashSet<string> _notTextOrEdge =
    [
        .. _grounds, "KpOnAccent", "KpAccentHover", "KpAccentPress", "KpAgentTint", "KpAgentTintStrong", "KpDangerTint", "KpDangerTintHover",
        "KpDangerTintPressed", "KpWarnTint", "KpSuccessTint", "KpScrim", "KpTimerAgent", "KpTimerPlain", "KpProgressTrack", "KpSpinnerRing",
        "KpSkeleton", "KpCommandChip", "KpDropDim", "KpDropTarget", "KpDropTargetLine", "KpSettingWordLine", "KpShareOptionRing",
        "KpShareOptionFill", "KpBgActiveHover", "KpBgRaised", "KpBgSearch", "KpBgSearchHover", "KpBgSearchFocused", "KpMatch",
        "KpMonogram1", "KpMonogram2", "KpMonogram3", "KpMonogram4", "KpMonogram5", "KpMonogram6", "KpMonogram7", "KpOnMonogram",
    ];

    private static Dictionary<string, ThemeVariant> Palettes => new()
    {
        ["Dark"] = ThemeVariant.Dark,
        ["HighContrastDark"] = HighContrast.Dark,
    };

    public static TheoryData<string, string, string> TextPairs()
    {
        var data = new TheoryData<string, string, string>();

        foreach (var palette in Palettes.Keys)
        {
            foreach (var token in _textTokens)
            {
                foreach (var ground in _grounds)
                {
                    data.Add(palette, token, ground);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TextPairs))]
    public Task Text_reads_on_every_ground(string palette, string token, string ground) => HeadlessSession.On(() =>
    {
        var variant = Palettes[palette];
        var minimum = variant == HighContrast.Dark ? _highText : _text;
        AssertReads(Colour(token, variant), Colour(ground, variant), minimum, $"{token} on {ground} in {palette}");
    });

    [Fact]
    public Task Text_on_the_accent_reads() => HeadlessSession.On(() =>
    {
        foreach (var fill in _accentFills)
        {
            AssertReads(Colour("KpOnAccent", ThemeVariant.Dark), Colour(fill, ThemeVariant.Dark), _onAccent, $"KpOnAccent on {fill} in Dark");
            AssertReads(Colour("KpOnAccent", HighContrast.Dark), Colour(fill, HighContrast.Dark), _highText, $"KpOnAccent on {fill} in HighContrastDark");
        }
    });

    [Fact]
    public Task The_focus_ring_and_the_accent_read_on_every_ground() => HeadlessSession.On(() =>
    {
        foreach (var (palette, variant) in Palettes)
        {
            foreach (var token in _focusTokens)
            {
                foreach (var ground in _grounds)
                {
                    AssertReads(Colour(token, variant), Colour(ground, variant), _edge, $"{token} on {ground} in {palette}");
                }
            }
        }
    });

    [Fact]
    public Task In_high_contrast_every_edge_reads_on_every_ground() => HeadlessSession.On(() =>
    {
        foreach (var token in _edgeTokens)
        {
            foreach (var ground in _untinted)
            {
                AssertReads(Colour(token, HighContrast.Dark), Colour(ground, HighContrast.Dark), _edge, $"{token} on {ground} in HighContrastDark");
            }
        }
    });

    [Fact]
    public Task High_contrast_lowers_no_pair() => HeadlessSession.On(() =>
    {
        foreach (var token in _textTokens.Concat(_edgeTokens).Concat(_focusTokens).Concat(_disabledTokens))
        {
            foreach (var ground in _untinted)
            {
                var raised = Contrast(Colour(token, HighContrast.Dark), Colour(ground, HighContrast.Dark));
                var plain = Contrast(Colour(token, ThemeVariant.Dark), Colour(ground, ThemeVariant.Dark));

                Assert.True(raised >= plain, $"{token} on {ground} is {raised:F2}:1 in high contrast and {plain:F2}:1 in dark");
            }
        }
    });

    [Fact]
    public Task A_control_edge_is_the_control_token_and_changes_under_the_pointer() => HeadlessSession.On(() =>
    {
        foreach (var (palette, variant) in Palettes)
        {
            foreach (var (rest, pointerOver) in _controlEdges)
            {
                Assert.Equal(Colour("KpBorderControl", variant), Colour(rest, variant));

                var change = Contrast(Colour(rest, variant), Colour(pointerOver, variant));
                Assert.True(change >= _visibleChange, $"{pointerOver} in {palette} is only {change:F2}:1 from {rest}");
            }
        }
    });

    [Fact]
    public Task Every_brush_in_the_tokens_is_measured_or_exempt_or_named_as_a_ground() => HeadlessSession.On(() =>
    {
        var tokens = Assert.IsType<ResourceDictionary>(AvaloniaXamlLoader.Load(new Uri("avares://keypaste-app/Theme/Tokens.axaml")));
        var keys = tokens.Where(pair => pair.Value is SolidColorBrush).Select(pair => (string)pair.Key).ToList();

        foreach (var palette in tokens.ThemeDictionaries.Values.OfType<ResourceDictionary>())
        {
            keys.AddRange(palette.Where(pair => pair.Value is SolidColorBrush).Select(pair => (string)pair.Key));
        }

        var measured = _textTokens.Concat(_edgeTokens).Concat(_focusTokens).Concat(_disabledTokens).ToHashSet();
        var unmeasured = keys.Distinct().Where(key => !measured.Contains(key) && !_notTextOrEdge.Contains(key)).ToList();
        Assert.True(unmeasured.Count == 0, string.Join(", ", unmeasured));
    });

    [Fact]
    public Task The_tokens_hold_dark_and_its_high_contrast_variant_and_no_light_palette() => HeadlessSession.On(() =>
    {
        var tokens = Assert.IsType<ResourceDictionary>(AvaloniaXamlLoader.Load(new Uri("avares://keypaste-app/Theme/Tokens.axaml")));

        Assert.Equal(new[] { ThemeVariant.Dark, HighContrast.Dark }.Select(variant => variant.Key), tokens.ThemeDictionaries.Keys.Select(variant => variant.Key));
    });

    private static void AssertReads(Color token, Color ground, double minimum, string what)
    {
        var ratio = Contrast(token, ground);
        Assert.True(ratio >= minimum, $"{what} is {ratio:F2}:1, under {minimum}:1");
    }

    /// <summary>A resource's colour as it draws over the window, so a translucent one is measured as it shows.</summary>
    private static Color Colour(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var value), $"{key} is not a {variant} resource");
        Assert.True(Application.Current!.TryGetResource("KpWindow", variant, out var window), $"KpWindow is not a {variant} resource");
        return Over(Assert.IsType<SolidColorBrush>(value).Color, Assert.IsType<SolidColorBrush>(window).Color);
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
