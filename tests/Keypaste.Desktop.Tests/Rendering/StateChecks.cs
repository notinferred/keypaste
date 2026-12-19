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
/// draws its focus and has a name a screen reader says.
/// </summary>
/// <remarks>
/// It draws the states in <c>drawn-states.json</c> beside this file, the drawings with public sample names, or the list KEYPASTE_STATES
/// names, and every group <see cref="DrawnStates"/> draws by hand, such as the vault screens. A finding fails the run for a state the list names as <c>finished</c>, by its ID; for the rest it is a warning, so an
/// area's findings are listed until it is rebuilt. With KEYPASTE_STATES_OUT set it also writes every finding to <c>checks.md</c> there.
/// The copy is refreshed from design/states.json's entries for its pages, the main window's and the item pane's, when one of them changes.
/// </remarks>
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
        var list = Environment.GetEnvironmentVariable("KEYPASTE_STATES") is { Length: > 0 } named ? named : Committed();
        var root = Environment.GetEnvironmentVariable("KEYPASTE_STATES_OUT");
        var scratch = Directory.CreateTempSubdirectory("keypaste-state-checks-").FullName;
        PlatformTheme.Set(PlatformThemeVariant.Dark);
        StringBuilder report = new("# Drawn states: sizes, zoom, direction and keyboard\n\n");
        List<string> findings = [];

        // A finished state the seeder can't show would pass unchecked, so its being missing at the drawings' own size is a finding, whatever the
        // reason; a state missing only at a size whose layout leaves its parts out, such as the list beside an open item at 200%, is reported.
        List<string> unshown = [];
        void Missing(string pass, IReadOnlyDictionary<string, string> missing, bool drawnSize = false) =>
            (drawnSize ? findings : unshown).AddRange(missing.Select(state => $"{pass}: {state.Key}: not drawn: {state.Value}"));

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
                    Missing(name, ScreenDrawing.DrawSeededStates(list, scratch, width, scaling), drawnSize: width == 1280 && zoom == 100);

                    foreach (var (_, draw) in DrawnStates.Groups)
                    {
                        draw(scratch, width, scaling);
                    }

                    Section(report, name, ScreenDrawing.CutOff);
                    findings.AddRange(ScreenDrawing.CutOff.Select(line => $"{name}: {line}"));
                }
                finally
                {
                    ScreenDrawing.CutOff = null;
                }
            }

            InterfaceZoom.Set(100);
            List<string> keyboard = [];
            void WalkState(Window window, string id) => keyboard.AddRange(Walk(window).Select(line => $"{id}: {line}"));
            Missing("keyboard", ScreenDrawing.DrawSeededStates(list, scratch, check: WalkState), drawnSize: true);

            foreach (var (_, draw) in DrawnStates.Groups)
            {
                draw(scratch, check: WalkState);
            }

            Section(report, "keyboard", keyboard);
            findings.AddRange(keyboard.Where(line => !line.Contains(": order: ", StringComparison.Ordinal)).Select(line => $"keyboard: {line}"));
        }
        finally
        {
            InterfaceZoom.Set(100);
            Directory.Delete(scratch, recursive: true);
        }

        if (root is { Length: > 0 })
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(root).FullName, "checks.md"), report.ToString());
        }

        var finished = Finished(list);
        var failing = findings.Where(line => finished.Any(id => line.Contains($" {id}: ", StringComparison.Ordinal) || line.StartsWith(id + ": ", StringComparison.Ordinal) || line.Contains($": {id}: ", StringComparison.Ordinal))).ToList();

        foreach (var line in findings.Except(failing).Concat(unshown).Distinct())
        {
            TestContext.Current.AddWarning(line);
        }

        Assert.True(failing.Count == 0, "findings in finished areas:\n" + string.Join('\n', failing.Distinct()));
    });

    // The states the list names as finished, by their IDs, each of which it or a group drawn by hand holds.
    private static List<string> Finished(string list)
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(list));
        var named = document.RootElement.TryGetProperty("finished", out var finished) ? finished.EnumerateArray().Select(state => state.GetString()!).ToList() : [];
        var listed = DrawnSample.Read(list).Select(state => state.Id).Concat(DrawnStates.Ids).ToHashSet(StringComparer.Ordinal);
        Assert.True(named.All(listed.Contains), "finished names states the list doesn't hold: " + string.Join(", ", named.Where(id => !listed.Contains(id))));
        return named;
    }

    private static string Committed()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar)) ?? throw new InvalidOperationException("keypaste.app.slnx not found above the tests");
        }

        return Path.Combine(directory, "tests", "Keypaste.Desktop.Tests", "Rendering", "drawn-states.json");
    }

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
        List<string> spoken = [];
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
            spoken.Add(said);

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

        // Each stop as it was named when reached: leaving a row being edited ends its editing, which renames or removes its stops.
        findings.Add("order: " + string.Join(" → ", spoken.Select(said => $"\"{said}\"")));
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
