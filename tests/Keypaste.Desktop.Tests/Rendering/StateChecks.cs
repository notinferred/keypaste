using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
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
        var states = GenericIds(List()).Concat(DrawnStates.Groups.Select(group => group.Name));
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

    internal static IEnumerable<string> GenericIds(string path) => DrawnStates.Listed(path).Except(DrawnStates.Ids, StringComparer.Ordinal);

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
    internal static List<string> Walk(Window window)
    {
        List<string> findings = [];
        HashSet<Control> stops = [];
        List<string> spoken = [];
        window.Focus();
        WindowInput.Drain();
        using var start = WithoutARing(window);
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

            if (!DrawsFocus(window, focused, box, before, after, frame))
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

    private static byte[] Pixels(WriteableBitmap frame, byte[]? spare)
    {
        using var buffer = frame.Lock();
        var length = buffer.RowBytes * buffer.Size.Height;
        var bytes = spare?.Length == length ? spare : new byte[length];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
        return bytes;
    }

    // A secret editor draws its caret, but a form field or an item row draws the line beneath it.
    private static Border? EditSurface(Control focused) => focused is SecretEditor
        ? focused.GetVisualAncestors().OfType<Border>().FirstOrDefault(part => part switch
        {
            { Name: "Frame", TemplatedParent: MaskedInput input } => input.Classes.Contains("field"),
            { Name: "Surface", TemplatedParent: FieldRow row } => row.Classes.Contains("item-field") && (row.Classes.Contains("editing") || row.Classes.Contains("draft")),
            _ => false,
        })
        : null;

    /// <summary>The window as it starts, without the ring of a control that has the keyboard already, as an open card's first one does, so that ring counts as drawn when Tab comes to it.</summary>
    private static WriteableBitmap WithoutARing(Window window)
    {
        var held = window.FocusManager?.GetFocusedElement() as Visual;
        var rings = window.GetVisualDescendants().OfType<AdornerLayer>().SelectMany(layer => layer.Children)
            .Where(ring => held is not null && ReferenceEquals(AdornerLayer.GetAdornedElement(ring), held) && ring.IsVisible).ToList();
        Show(false);
        var frame = window.CaptureRenderedFrame()!;
        Show(true);
        return frame;

        void Show(bool visible)
        {
            rings.ForEach(ring => ring.IsVisible = visible);
            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            WindowInput.Drain();
        }
    }

    private static bool DrawsFocus(Window window, Control focused, Rect box, byte[] before, byte[] after, WriteableBitmap frame)
    {
        var size = frame.PixelSize;
        var changed = Changed(before, after, size, box, window.RenderScaling);
        if (EditSurface(focused) is not { } surface || surface.TransformToVisual(window) is not { } transform)
        {
            return changed >= _leastFocusPixels;
        }

        // A name and value share the same underline. Tab can change the editor, the line, or both.
        var line = new Rect(0, surface.Bounds.Height - 4, surface.Bounds.Width, 4).TransformToAABB(transform);
        if (changed < _leastFocusPixels && Changed(before, after, size, line, window.RenderScaling) < _leastFocusPixels)
        {
            return false;
        }

        // The previous stop’s ring disappearing can change those pixels even if the editor has no line.
        var ink = Assert.IsType<BoxShadows>(surface.FindResource(window.ActualThemeVariant, "KpEditLine"))[0].Color;
        var red = frame.Format == PixelFormat.Rgba8888 ? 0 : 2;
        var blue = 2 - red;
        var pixels = PixelRect.FromRect(line, window.RenderScaling).Intersect(new PixelRect(size));
        var marked = 0;

        for (var y = pixels.Y; y < pixels.Bottom; y++)
        {
            for (var x = pixels.X; x < pixels.Right; x++)
            {
                var at = (y * size.Width + x) * 4;
                if (after[at + red] == ink.R && after[at + 1] == ink.G && after[at + blue] == ink.B)
                {
                    marked++;
                }
            }
        }

        return marked >= _leastFocusPixels;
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
