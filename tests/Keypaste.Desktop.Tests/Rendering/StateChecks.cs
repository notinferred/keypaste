using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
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
/// area's findings are listed until it is rebuilt. Each state, or group drawn by hand, is its own case for each pass, since the session has one UI
/// thread: one case drawing them all held it longer than the run's hang timeout, and every other UI test of the run waited behind it.
/// With KEYPASTE_STATES_OUT set each case also writes its findings to <c>checks/&lt;state&gt; &lt;pass&gt;.md</c> there.
/// The copy is refreshed from design/states.json's entries for its pages, the main window's and the item pane's, when one of them changes.
/// </remarks>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
[Trait("Needs", "LinuxOnly")]
public sealed class StateChecks(StateChecks.Inputs inputs) : IClassFixture<StateChecks.Inputs>
{
    // More stops than any drawn state has controls, so a walk that never comes back says so rather than running on.
    private const int _mostStops = 80;

    // A focus ring changes at least this many pixels of its control's box; a caret alone changes fewer.
    private const int _leastFocusPixels = 12;

    // Each way a state is checked: a size, zoom or direction it is drawn at, or the keyboard walk at the drawings' own size.
    private static readonly (string Name, int Width, double Scaling, int Zoom, bool RightToLeft)[] _passes =
    [
        ("2x", 1280, 2, 100, false), ("1100 px", 1100, 1, 100, false), ("860 px", 860, 1, 100, false),
        ("200% zoom", 1280, 1, 200, false), ("right to left", 1280, 1, 100, true), ("keyboard", 1280, 1, 100, false),
    ];

    /// <summary>Each state the list holds and each group drawn by hand, with each pass, so each case holds the UI thread for one drawing's checks.</summary>
    public static TheoryData<string, string> StatesAndPasses()
    {
        var states = DrawnStates.Listed(List()).Concat(DrawnStates.Groups.Select(group => group.Name));
        return [.. from state in states from pass in _passes select (state, pass.Name)];
    }

    [Fact]
    public void The_finished_list_names_only_states_it_or_a_group_drawn_by_hand_holds() => inputs.Finished();

    [Theory]
    [MemberData(nameof(StatesAndPasses))]
    public Task Each_drawn_state_holds_at_every_size_and_from_the_keyboard(string state, string pass) => HeadlessSession.On(() =>
    {
        var root = Environment.GetEnvironmentVariable("KEYPASTE_STATES_OUT");
        var (name, width, scaling, zoom, rightToLeft) = _passes.Single(each => each.Name == pass);
        var group = DrawnStates.Groups.SingleOrDefault(each => each.Name == state);
        StringBuilder report = new($"# {state}: {pass}\n\n");
        List<string> findings = [];

        // A finished state the seeder can't show would pass unchecked, so its being missing at the drawings' own size is a finding, whatever the
        // reason; a state missing only at a size whose layout leaves its parts out, such as the list beside an open item at 200%, is reported.
        List<string> unshown = [];
        var drawnSize = width == 1280 && zoom == 100;

        void Draw(Action<Window, string>? check)
        {
            if (group.Draw is { } draw)
            {
                draw(ScreenDrawing.NoExport, width, scaling, check);
            }
            else
            {
                (drawnSize ? findings : unshown).AddRange(ScreenDrawing.DrawSamples(inputs.Named(state), ScreenDrawing.NoExport, width, scaling, check)
                    .Select(missing => $"{name}: {missing.Key}: not drawn: {missing.Value}"));
            }
        }

        try
        {
            if (name == "keyboard")
            {
                List<string> keyboard = [];
                Draw((window, id) => keyboard.AddRange(Walk(window).Select(line => $"{id}: {line}")));
                Section(report, name, keyboard);
                findings.AddRange(keyboard.Where(line => !line.Contains(": order: ", StringComparison.Ordinal)).Select(line => $"keyboard: {line}"));
            }
            else
            {
                InterfaceZoom.Set(zoom);
                using var direction = rightToLeft ? PseudoLocale.RightToLeft() : null;
                ScreenDrawing.CutOff = [];

                try
                {
                    Draw(check: null);
                    Section(report, name, ScreenDrawing.CutOff);
                    findings.AddRange(ScreenDrawing.CutOff.Select(line => $"{name}: {line}"));
                }
                finally
                {
                    ScreenDrawing.CutOff = null;
                }
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
        }

        if (root is { Length: > 0 })
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "checks")).FullName, $"{state} {pass}.md"), report.ToString());
        }

        var finished = inputs.Finished();
        var failing = findings.Where(line => finished.Any(id => line.Contains($" {id}: ", StringComparison.Ordinal) || line.StartsWith(id + ": ", StringComparison.Ordinal) || line.Contains($": {id}: ", StringComparison.Ordinal))).ToList();

        foreach (var line in findings.Except(failing).Concat(unshown).Distinct())
        {
            TestContext.Current.AddWarning(line);
        }

        Assert.True(failing.Count == 0, "findings in finished areas:\n" + string.Join('\n', failing.Distinct()));
    });

    // The list of drawn states: the one KEYPASTE_STATES names, or the committed copy beside this file.
    private static string List() => Environment.GetEnvironmentVariable("KEYPASTE_STATES") is { Length: > 0 } named ? named : Committed();

    /// <summary>One snapshot of the samples and the finished IDs for all passes in this test class.</summary>
    public sealed class Inputs
    {
        private readonly ILookup<string, (string Id, string File, DrawnSample? Sample)> _byId;
        private readonly List<string> _finished;
        private readonly List<string> _missing;

        public Inputs()
            : this(List())
        {
        }

        internal Inputs(string path)
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var list = document.RootElement;
            _byId = DrawnSample.Read(list).ToLookup(state => state.Id, StringComparer.Ordinal);
            _finished = list.TryGetProperty("finished", out var finished) ? [.. finished.EnumerateArray().Select(state => state.GetString()!)] : [];
            var grouped = DrawnStates.Ids.ToHashSet(StringComparer.Ordinal);
            _missing = [.. _finished.Where(id => !_byId.Contains(id) && !grouped.Contains(id))];
        }

        internal IEnumerable<(string Id, string File, DrawnSample? Sample)> Named(string id) => _byId[id];

        internal IReadOnlyList<string> Finished()
        {
            Assert.True(_missing.Count == 0, "finished names states the list doesn't hold: " + string.Join(", ", _missing));
            return _finished;
        }
    }

    internal static string Committed()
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
        HashSet<Control> stops = [];
        List<string> spoken = [];
        window.Focus();
        WindowInput.Drain();
        using var start = window.CaptureRenderedFrame()!;
        var before = Pixels(start, null);
        byte[]? spare = null;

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

            if (!stops.Add(focused))
            {
                break;
            }

            using var frame = window.CaptureRenderedFrame()!;
            var after = Pixels(frame, spare);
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

            spare = before;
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

    private static byte[] Pixels(Avalonia.Media.Imaging.WriteableBitmap frame, byte[]? spare)
    {
        using var buffer = frame.Lock();
        var length = buffer.RowBytes * buffer.Size.Height;
        var bytes = spare?.Length == length ? spare : new byte[length];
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
