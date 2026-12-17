using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Checks each drawn state the seeder shows where no drawing exists: at twice the pixels, at the 1100 and 860 breakpoints, at 200%
/// interface zoom and right to left, nothing is cut off, overprinted or unlabelled (<see cref="ReachableControls"/>,
/// <see cref="LabelledFields"/>); and from the keyboard alone, Tab reaches each control in turn, each one it reaches is on show,
/// draws its focus and has a name a screen reader says. It runs only when KEYPASTE_STATES names the list of drawn states, and
/// writes <c>checks.md</c>, one line per finding, into KEYPASTE_STATES_OUT:
/// <code>
/// KEYPASTE_STATES_OUT=/tmp/states KEYPASTE_STATES=&lt;states.json&gt; bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.StateChecks
/// </code>
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class StateChecks
{
    // More stops than any drawn state has controls, so a walk that never comes back says so rather than running on.
    private const int _mostStops = 80;

    // A focus ring changes at least this many pixels of its control's box; a caret alone changes fewer.
    private const int _leastFocusPixels = 12;

    [Fact]
    public Task The_drawn_states_hold_at_every_size_and_from_the_keyboard() => HeadlessSession.On(() =>
    {
        var list = Environment.GetEnvironmentVariable("KEYPASTE_STATES");
        var root = Environment.GetEnvironmentVariable("KEYPASTE_STATES_OUT");
        Assert.SkipWhen(string.IsNullOrEmpty(list) || string.IsNullOrEmpty(root), "KEYPASTE_STATES or KEYPASTE_STATES_OUT is not set");
        var output = Directory.CreateDirectory(root!).FullName;
        var scratch = Directory.CreateTempSubdirectory("keypaste-state-checks-").FullName;
        PlatformTheme.Set(PlatformThemeVariant.Dark);
        StringBuilder report = new("# Drawn states: sizes, zoom, direction and keyboard\n\n");

        try
        {
            foreach (var (name, width, scaling, zoom, rightToLeft) in new (string, int, double, int, bool)[]
            {
                ("2x", 1280, 2, 100, false), ("1100 px", 1100, 1, 100, false), ("860 px", 860, 1, 100, false),
                ("200% zoom", 1280, 1, 200, false), ("right to left", 1280, 1, 100, true),
            })
            {
                InterfaceZoom.Set(zoom);
                using var direction = rightToLeft ? PseudoLocale.RightToLeft() : null;
                ScreenDrawing.CutOff = [];

                try
                {
                    ScreenDrawing.DrawSeededStates(list!, scratch, width, scaling);
                    Section(report, name, ScreenDrawing.CutOff);
                }
                finally
                {
                    ScreenDrawing.CutOff = null;
                }
            }

            InterfaceZoom.Set(100);
            List<string> keyboard = [];
            ScreenDrawing.DrawSeededStates(list!, scratch, check: (window, id) => keyboard.AddRange(Walk(window).Select(line => $"{id}: {line}")));
            Section(report, "keyboard", keyboard);
        }
        finally
        {
            InterfaceZoom.Set(100);
            Directory.Delete(scratch, recursive: true);
        }

        File.WriteAllText(Path.Combine(output, "checks.md"), report.ToString());
    });

    private static void Section(StringBuilder report, string name, List<string> lines)
    {
        report.Append("## ").Append(name).Append("\n\n");
        report.Append(lines.Count == 0 ? "Nothing found.\n" : string.Join('\n', lines.Distinct().Select(line => "- " + line)) + "\n");
        report.Append('\n');
    }

    /// <summary>Tab from the window's start until the keyboard comes back round: each stop in order, and each that is hidden, unnamed or draws no focus.</summary>
    private static List<string> Walk(Window window)
    {
        List<string> findings = [];
        List<Control> stops = [];
        window.Focus();
        WindowInput.Drain();
        using var start = window.CaptureRenderedFrame()!;
        var before = Pixels(start);

        for (var stop = 0; stop < _mostStops; stop++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            WindowInput.Drain();

            if (window.FocusManager?.GetFocusedElement() is not Control focused)
            {
                findings.Add($"Tab {stop + 1} reaches nothing");
                break;
            }

            if (stops.Contains(focused))
            {
                break;
            }

            stops.Add(focused);
            using var frame = window.CaptureRenderedFrame()!;
            var after = Pixels(frame);
            var box = focused.TranslatePoint(default, window) is { } at ? new Rect(at, focused.Bounds.Size).Inflate(4) : default;
            var said = Spoken(focused);

            if (!focused.IsEffectivelyVisible || box.Width <= 8 || !new Rect(window.ClientSize).Intersects(box))
            {
                findings.Add($"stop {stops.Count} ({Describe(focused)}) is not on show");
            }

            if (string.IsNullOrWhiteSpace(said))
            {
                findings.Add($"stop {stops.Count} ({Describe(focused)}) has no name");
            }

            if (Changed(before, after, frame.PixelSize, box, window.RenderScaling) < _leastFocusPixels)
            {
                findings.Add($"stop {stops.Count} ({Describe(focused)}, \"{said}\") draws no focus");
            }

            before = after;
        }

        if (stops.Count == _mostStops)
        {
            findings.Add($"Tab never came back round after {_mostStops} stops");
        }

        findings.Add("order: " + string.Join(" → ", stops.Select(stop => $"\"{Spoken(stop)}\"")));
        return findings;
    }

    private static string Spoken(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name : ControlAutomationPeer.CreatePeerForElement(control).GetName();

    private static string Describe(Control control) => control.Name is { Length: > 0 } name ? $"{control.GetType().Name} {name}" : control.GetType().Name;

    private static byte[] Pixels(Avalonia.Media.Imaging.WriteableBitmap frame)
    {
        using var buffer = frame.Lock();
        var bytes = new byte[buffer.RowBytes * buffer.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
        return bytes;
    }

    private static int Changed(byte[] before, byte[] after, PixelSize size, Rect box, double scaling)
    {
        var pixels = PixelRect.FromRect(box, scaling).Intersect(new PixelRect(size));
        var changed = 0;

        for (var y = pixels.Y; y < pixels.Bottom; y++)
        {
            for (var x = pixels.X; x < pixels.Right; x++)
            {
                var at = (y * size.Width + x) * 4;
                changed += Math.Abs(before[at] - after[at]) + Math.Abs(before[at + 1] - after[at + 1]) + Math.Abs(before[at + 2] - after[at + 2]) > 24 ? 1 : 0;
            }
        }

        return changed;
    }
}
