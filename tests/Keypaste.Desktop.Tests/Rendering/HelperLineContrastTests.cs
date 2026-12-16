using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// A helper line that says something worth knowing, such as "keypaste can't recover this password", reads on the ground it is
/// drawn on: 4.5:1 in dark and 7:1 in high contrast, measured from the colours the drawn screen resolves, not from the tokens.
/// </summary>
[Trait("Level", "UI")]
public sealed class HelperLineContrastTests
{
    // The classes a helper line wears; a sheet's footer line is found by where it sits.
    private static readonly string[] _helperClasses = ["fw-note", "hint", "claim-always", "claim-foot-line"];

    public static TheoryData<string> Variants() => ["Dark", "HighContrastDark"];

    [Theory]
    [MemberData(nameof(Variants))]
    public Task Every_helper_line_reads_on_its_ground(string palette) => HeadlessSession.On(async () =>
    {
        var variant = palette == "Dark" ? ThemeVariant.Dark : Keypaste.Desktop.Platform.HighContrast.Dark;
        var minimum = palette == "Dark" ? 4.5 : 7;
        var measured = new List<string>();
        var failures = new List<string>();

        void Measure(Window window, string where)
        {
            window.RequestedThemeVariant = variant;
            window.Show();
            WindowInput.Drain();

            foreach (var line in window.GetVisualDescendants().OfType<TextBlock>().Where(IsHelperLine).Where(line => line.IsEffectivelyVisible && !string.IsNullOrEmpty(line.Text)))
            {
                var ratio = Contrast(Assert.IsAssignableFrom<ISolidColorBrush>(line.Foreground).Color, Ground(line, variant));
                measured.Add(line.Text!);

                if (ratio < minimum)
                {
                    failures.Add($"{where}: '{line.Text}' is {ratio:F2}:1");
                }
            }

            window.Close();
        }

        using (var home = new TempHome())
        {
            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
            using var create = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker { NewPath = Path.Combine(home.Path, "created.kdbx") }, () => { });
            await create.StartCreateAsync();
            Measure(new Window { Width = 900, Height = 1000, Content = new UnlockView { DataContext = create } }, "the create form");
        }

        var ask = ApprovalPrompt.For("claude-code", new EntryName("billing", "STRIPE_KEY"), "password", "Needed to run the tests.", "claude-code") with
        {
            Identity = new RequesterIdentity("Claude Code", null),
            OffersAlways = true,
        };
        var card = new ApprovalViewModel(ask);
        card.Arm();
        Measure(new ApprovalWindow(card), "an approval card");

        var foot = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        foot.Classes.Add("sheet-foot");
        foot.Children.Add(new TextBlock { Text = "Send the two separately." });
        var hint = new TextBlock { Text = "Click a name or value to edit it" };
        hint.Classes.Add("hint");
        var sheet = new Border { Child = new StackPanel { Children = { hint, foot } } };
        sheet.Classes.Add("dialog");
        Measure(new Window { Width = 600, Height = 300, Content = sheet }, "a sheet");

        Assert.Contains(Resources.Strings.KeypasteCantRecoverThisPassword, measured);
        Assert.Contains("Send the two separately.", measured);
        Assert.Contains("Click a name or value to edit it", measured);
        Assert.True(measured.Count >= 4, $"only {measured.Count} helper lines were found: {string.Join(" | ", measured)}");
        Assert.True(failures.Count == 0, $"under {minimum}:1 in {palette}: {string.Join("; ", failures)}");
    });

    private static bool IsHelperLine(TextBlock line) =>
        _helperClasses.Any(line.Classes.Contains) || line.Parent is Grid parent && parent.Classes.Contains("sheet-foot");

    /// <summary>The first opaque-enough ground behind a control, each translucent one laid over what is behind it.</summary>
    private static Color Ground(Visual from, ThemeVariant variant)
    {
        var layers = new List<Color>();

        foreach (var ancestor in from.GetVisualAncestors())
        {
            var brush = ancestor switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                TemplatedControl control => control.Background,
                _ => null,
            };

            if (brush is ISolidColorBrush { Color.A: > 0 } solid)
            {
                layers.Add(solid.Color);

                if (solid.Color.A == 255)
                {
                    break;
                }
            }
        }

        Assert.True(Application.Current!.TryGetResource("KpWindow", variant, out var under), $"KpWindow is not a {variant} resource");
        var colour = Assert.IsAssignableFrom<ISolidColorBrush>(under).Color;

        for (var i = layers.Count - 1; i >= 0; i--)
        {
            colour = Over(layers[i], colour);
        }

        return colour;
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
