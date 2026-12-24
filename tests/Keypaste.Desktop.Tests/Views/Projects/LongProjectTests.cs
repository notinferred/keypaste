using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A long project builds only the rows around the part in view, and the keyboard, a screen reader, a shown value and a row being edited work on rows that come and go.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class LongProjectTests
{
    private const int _count = 80;

    // The shell's own sample variable, which sorts after them all.
    private const string _last = "STRIPE_KEY";

    [Theory]
    [InlineData(100, FlowDirection.LeftToRight)]
    [InlineData(100, FlowDirection.RightToLeft)]
    [InlineData(200, FlowDirection.LeftToRight)]
    [InlineData(200, FlowDirection.RightToLeft)]
    public Task Only_the_rows_around_the_part_in_view_are_built(int zoom, FlowDirection reads) => HeadlessSession.On(() =>
    {
        using var zoomed = new Zoomed(zoom);
        using var shell = Open(out _);
        Read(shell, reads);
        var row = Built(shell)[0].Row.Bounds.Height;
        Assert.InRange(Built(shell).Count, 1, _count / 2);
        Assert.Equal(Key(0), Built(shell)[0].Key);

        foreach (var part in new[] { 0.5, 1, 0.25, 0 })
        {
            ScrollTo(shell, part);
            var built = Built(shell);
            Assert.InRange(built.Count, 1, _count / 2);
            Assert.Equal(built.Select(found => found.Index), Enumerable.Range(built[0].Index, built.Count));
            Assert.All(built, found => Assert.Equal(found.Index > 0, found.Row.GetValue(GroupedRows.FollowsARowProperty)));
            Assert.Equal(built[0].Row.TranslatePoint(default, Page(shell))!.Value.Y + ((built.Count - 1) * row), built[^1].Row.TranslatePoint(default, Page(shell))!.Value.Y, 1.0);

            // The part in view holds rows from its top to its bottom, whatever was built before.
            var bottom = Page(shell).Viewport.Height;
            Assert.True(part == 0 || built[0].Row.TranslatePoint(default, Page(shell))!.Value.Y <= 0, $"nothing is drawn at the top, {part} down");
            Assert.True(part == 1 || built[^1].Row.TranslatePoint(new Point(0, row), Page(shell))!.Value.Y >= bottom, $"nothing is drawn at the bottom, {part} down");
        }

        ScrollTo(shell, 1);
        Assert.Equal(_last, Built(shell)[^1].Key);
    });

    /// <summary>Tab goes through every row and on to Add a variable, and Shift+Tab back through them all, each scrolled into view.</summary>
    [Theory]
    [InlineData(1280, 800, 100, FlowDirection.LeftToRight)]
    [InlineData(720, 520, 100, FlowDirection.LeftToRight)]
    [InlineData(1280, 800, 200, FlowDirection.LeftToRight)]
    [InlineData(1280, 800, 100, FlowDirection.RightToLeft)]
    public Task Tab_reaches_every_row_both_ways(double width, double height, int zoom, FlowDirection reads) => HeadlessSession.On(() =>
    {
        using var zoomed = new Zoomed(zoom);
        using var shell = Open(out _);
        Read(shell, reads);
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.Settle();
        Assert.True(Built(shell)[0].Row.GetVisualDescendants().OfType<RevealButton>().First().Focus(NavigationMethod.Tab));
        var down = Walk(RawInputModifiers.None, focused => focused is Button { Name: "AddVariable" });
        Assert.Equal(Keys(), down);
        var up = Walk(RawInputModifiers.Shift, focused => RowKey(focused) == Key(0));
        Assert.Equal(Keys().Reverse(), up);

        List<string> Walk(RawInputModifiers with, Func<Control, bool> ends)
        {
            List<string> keys = [];

            for (var press = 0; press < _count * 12; press++)
            {
                var focused = (Control)shell.Window.FocusManager!.GetFocusedElement()!;

                if (RowKey(focused) is { } key && keys.LastOrDefault() != key)
                {
                    keys.Add(key);
                    Assert.InRange(focused.TranslatePoint(default, Page(shell))!.Value.Y, -1, Page(shell).Viewport.Height);
                }

                if (ends(focused))
                {
                    return keys;
                }

                shell.Window.KeyPressQwerty(PhysicalKey.Tab, with);
                shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, with);
                RenderedShell.Drain();
            }

            throw new InvalidOperationException($"Tab stopped getting on at {keys.LastOrDefault()}");
        }
    });

    /// <summary>A value shown hides as its row scrolls out, is on no other row, and is still hidden when its row is back.</summary>
    [Fact]
    public Task A_shown_value_is_hidden_once_its_row_is_out_of_view_and_stays_hidden() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        var cell = Values(shell).First();
        cell.BeginReveal();
        shell.Settle();
        Assert.Equal(Value(0), cell.Rendered);

        ScrollTo(shell, 0.5);
        AssertNoneShown();
        ScrollTo(shell, 0);
        AssertNoneShown();

        void AssertNoneShown() => Assert.All(shell.Window.GetVisualDescendants().OfType<RevealedValue>(), value =>
        {
            Assert.False(value.IsRevealed);
            Assert.DoesNotContain("demo-", value.Rendered, StringComparison.Ordinal);
        });
    });

    /// <summary>A shown value whose Reveal has the keyboard hides as well, while its row keeps the keyboard.</summary>
    [Fact]
    public Task A_shown_value_with_the_keyboard_is_hidden_out_of_view_too() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        var cell = Values(shell).First();
        var reveal = Built(shell)[0].Row.GetVisualDescendants().OfType<RevealButton>().First();
        Assert.True(reveal.Focus());
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal(Value(0), cell.Rendered);

        ScrollTo(shell, 1);
        Assert.False(cell.IsRevealed);
        Assert.DoesNotContain("demo-", cell.Rendered, StringComparison.Ordinal);
        Assert.True(reveal.IsFocused);
    });

    /// <summary>A row given to another variable keeps nothing of the one before: no value, name or subject.</summary>
    [Fact]
    public Task A_reused_row_holds_nothing_of_the_variable_before() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        var cell = Values(shell).First();
        cell.BeginReveal();
        shell.Settle();
        var source = cell.Source;
        Assert.Equal(Value(0), cell.Rendered);

        ScrollTo(shell, 1);
        Assert.DoesNotContain("demo-", cell.Rendered, StringComparison.Ordinal);
        Assert.NotSame(source, cell.Source);
        Assert.All(Built(shell).Where(found => found.Row.GetVisualDescendants().Contains(cell)), found => Assert.NotEqual(Key(0), found.Key));
    });

    /// <summary>The arrows, Page Up, Page Down, Home, End, a letter and Tab do in a long list what they do in one with every row built.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(5, true)]
    public Task Every_key_does_what_it_does_with_all_rows_built(int from, bool atItsEnd) => HeadlessSession.On(() =>
    {
        PhysicalKey[] keys =
        [
            PhysicalKey.ArrowDown, PhysicalKey.ArrowUp, PhysicalKey.PageDown, PhysicalKey.PageDown, PhysicalKey.ArrowDown, PhysicalKey.Tab,
            PhysicalKey.End, PhysicalKey.PageDown, PhysicalKey.K, PhysicalKey.PageUp, PhysicalKey.Home, PhysicalKey.Tab, PhysicalKey.PageUp, PhysicalKey.ArrowUp,
        ];
        var (all, inView) = (Walk(true), Walk(false));
        Assert.Contains(all, step => step.Offset > 0);
        Assert.Equal(all, inView);
        Assert.Equal(atItsEnd, all.Exists(step => step.Row == Key(from + 1)));

        List<(PhysicalKey Key, string? Row, string On, double Offset)> Walk(bool buildsAll)
        {
            using var shell = Open(out _);

            if (buildsAll)
            {
                Rows(shell).ItemsPanel = new FuncTemplate<Panel?>(() => new GroupedRows());
                shell.Settle();
                Assert.Equal(_count + 1, Built(shell).Count);
            }

            var stops = Built(shell)[from].Row.GetVisualDescendants().OfType<Button>().Where(button => button is { Focusable: true, IsEffectivelyVisible: true, IsTabStop: true });
            Assert.True((atItsEnd ? stops.Last() : stops.First()).Focus(NavigationMethod.Tab));
            return [.. keys.Select(key =>
            {
                shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
                shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
                shell.Settle();
                var focused = (Control)shell.Window.FocusManager!.GetFocusedElement()!;
                return (key, RowKey(focused), focused.GetType().Name, Math.Round(Page(shell).Offset.Y));
            })];
        }
    });

    /// <summary>A row not built is built and brought wholly into view, from above and from below, however high the rows between turn out.</summary>
    [Fact]
    public Task A_row_out_of_view_is_scrolled_to() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        shell.Window.Styles.Add(HighRow(_count / 2));

        foreach (var index in new[] { 60, 3, _count, 41, 0 })
        {
            Rows(shell).ScrollIntoView(index);
            shell.Settle();
            var row = Built(shell).Single(found => found.Index == index).Row;
            Assert.InRange(row.TranslatePoint(default, Page(shell))!.Value.Y, -1, Page(shell).Viewport.Height - row.Bounds.Height + 1);
        }
    });

    /// <summary>Linking, restoring or picking gives the keyboard to the variable's row, wherever the page was.</summary>
    [Fact]
    public Task The_keyboard_goes_to_a_mended_row_out_of_view() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        ScrollTo(shell, 1);
        shell.Window.FocusManager!.Focus(null);
        project.ReturnTo(Key(5));
        shell.Settle();

        Assert.Equal(Key(5), RowKey((Control)shell.Window.FocusManager!.GetFocusedElement()!));
        Assert.Contains(Built(shell), found => found.Index == 5);
    });

    /// <summary>A copy's check mark belongs to the variable copied, not to the row that drew it.</summary>
    [Fact]
    public Task A_copied_mark_goes_to_no_other_variable() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out _);
        var cell = Built(shell)[0].Row.GetVisualDescendants().OfType<CopyableValue>().First(found => found.IsEffectivelyVisible);
        shell.Hover(cell);
        shell.Tap(cell.CopyButton);
        await shell.Session.WritingAsync(() => true);
        shell.Settle();
        Assert.Contains(":copied", cell.Classes);
        Assert.Equal(Value(0), shell.Clipboard.Content);

        // The keyboard would hold the pressed row.
        Assert.True(shell.Window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "ProjectMore").Focus());
        ScrollTo(shell, 0.5);
        Assert.All(Built(shell), found => Assert.DoesNotContain(found.Row.GetVisualDescendants().OfType<CopyableValue>(), copied => copied.Classes.Contains(":copied")));
    });

    /// <summary>A screen reader finds each row built, named by its variable with its place in the whole list, and never a value.</summary>
    [Fact]
    public Task A_screen_reader_hears_each_rows_place_in_the_whole_list() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);

        foreach (var part in new[] { 0, 0.5, 1, 0.4 })
        {
            ScrollTo(shell, part);
            var held = shell.Window.GetVisualDescendants().OfType<FieldRow>().Where(row => row is { IsEffectivelyVisible: true, DataContext: EnvKeyRow }).Select(row => ((EnvKeyRow)row.DataContext!).Key).ToList();
            Assert.Equal(Built(shell).Select(found => found.Key), held);
            Assert.All(Built(shell), found =>
            {
                var peer = ControlAutomationPeer.CreatePeerForElement(found.Row);
                Assert.Equal(found.Key, peer.GetName());
                Assert.Equal((found.Index + 1, _count + 1), (AutomationProperties.GetPositionInSet(found.Row), AutomationProperties.GetSizeOfSet(found.Row)));
            });
            Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), control =>
                ControlAutomationPeer.CreatePeerForElement(control).GetName()?.Contains("demo-", StringComparison.Ordinal) == true);
        }
    });

    /// <summary>A value being typed is kept while its row is scrolled out, and its row coming back takes no keyboard, moves nothing and says nothing again.</summary>
    [Fact]
    public Task A_row_being_edited_comes_back_as_it_was_and_takes_no_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Assert.True(Row(project, 2).Variable!.ReplaceCommand.CanExecute(null));
        Row(project, 2).Variable!.ReplaceCommand.Execute(null);
        shell.Settle();
        Assert.True(Editor().IsKeyboardFocusWithin);
        WindowInput.Type(shell.Window, "typed");
        var elsewhere = shell.Window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "ProjectMore");
        Assert.True(elsewhere.Focus());

        ScrollTo(shell, 1);
        Assert.DoesNotContain(Built(shell), found => found.Index == 2);
        Page(shell).Offset = new Vector(0, 200);
        shell.Settle();

        Assert.Contains(Built(shell), found => found.Index == 2);
        Assert.Equal(200, Page(shell).Offset.Y);
        Assert.True(elsewhere.IsFocused);
        Assert.Equal(5, Editor().MaskedLength);

        MaskedInput Editor() => shell.Window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.IsEffectivelyVisible && input.Name == "ReplacementEnvValue");
    });

    /// <summary>Asking to remove a variable is said once, not again each time its row comes back.</summary>
    [Fact]
    public Task A_question_in_a_row_is_said_once() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Row(project, 2).Variable!.RemoveCommand.Execute(null);
        shell.Settle();
        var live = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live"));
        Assert.Contains(Key(2), live.Text, StringComparison.Ordinal);
        Assert.True(shell.Window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "ProjectMore").Focus());

        ScrollTo(shell, 1);
        Announcer.Clear(shell.Window);
        ScrollTo(shell, 0);
        shell.Settle();

        Assert.True(Row(project, 2).Variable!.IsConfirmingRemove);
        Assert.Equal(string.Empty, live.Text);
    });

    /// <summary>A save far down the list makes the rows again and leaves the page where it was.</summary>
    [Fact]
    public Task A_save_leaves_the_page_where_it_was() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var project);
        ScrollTo(shell, 0.5);
        var (offset, first) = (Page(shell).Offset.Y, Built(shell)[0].Key);

        Assert.Equal(Keypaste.Desktop.Session.WriteOutcome.Saved, (await shell.Session.WriteAsync(vault => vault.AddTag(new EntryName("services", "Many"), "later"), added => added)).Outcome);
        project.Reload();
        shell.Settle();

        Assert.Equal(offset, Page(shell).Offset.Y, 1.0);
        Assert.Equal(first, Built(shell)[0].Key);
    });

    /// <summary>A row that grows as its value is shown stays where it is and moves only the rows below it, and no scroll after that jumps.</summary>
    [Theory]
    [InlineData(6)]
    [InlineData(80)]
    public Task A_row_that_grows_moves_only_the_rows_below_it(int lines) => HeadlessSession.On(() =>
    {
        const int Tall = _count / 2;
        using var shell = Open(out _, string.Join('\n', Enumerable.Range(0, lines).Select(Value)));
        shell.Window.Styles.Add(new Style(found => found.OfType<RevealedValue>()) { Setters = { new Setter(RevealedValue.KeepsMaskRoomProperty, false) } });
        ScrollTo(shell, 0.5);
        var before = Places(shell);
        var row = Built(shell).Single(found => found.Index == Tall).Row;
        var rest = row.Bounds.Height;

        shell.Tap(row.GetVisualDescendants().OfType<CopyableValue>().First(cell => cell.IsEffectivelyVisible).RevealToggle);
        shell.Settle();
        Assert.True(row.Bounds.Height > rest * 2);
        Assert.All(Places(shell), place => Assert.Equal(before.GetValueOrDefault(place.Key, place.Value) + (place.Key > Tall && before.ContainsKey(place.Key) ? row.Bounds.Height - rest : 0), place.Value, 1.0));

        AssertNoJump(shell, 40);
        Assert.Equal(_last, Built(shell)[^1].Key);
        AssertNoJump(shell, -40);
        Assert.Equal(Key(0), Built(shell)[0].Key);
    });

    /// <summary>A row above that is higher than was guessed before it was built leaves the rows in view where they are as it is scrolled to.</summary>
    [Fact]
    public Task A_row_higher_than_guessed_moves_nothing_as_it_is_scrolled_to() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        shell.Window.Styles.Add(HighRow(_count / 2));
        ScrollTo(shell, 1);
        var guessed = Page(shell).Extent.Height;

        AssertNoJump(shell, -40);
        Assert.True(Page(shell).Extent.Height > guessed + 100, "the high row was never drawn");
        Assert.Equal(Key(0), Built(shell)[0].Key);
    });

    [Fact]
    public Task Another_window_width_leaves_the_page_where_it_was() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        ScrollTo(shell, 0.5);
        var (offset, first) = (Page(shell).Offset.Y, Built(shell)[0].Key);

        shell.Window.Width -= 200;
        shell.Settle();

        Assert.Equal(offset, Page(shell).Offset.Y, 1.0);
        Assert.Equal(first, Built(shell)[0].Key);
    });

    /// <summary>Scrolls to the list's end step by step, each moving every row in view by the step alone.</summary>
    private static void AssertNoJump(RenderedShell shell, double step)
    {
        var page = Page(shell);

        for (var press = 0; press < 1000; press++)
        {
            var (before, from) = (Places(shell), page.Offset.Y);
            var to = Math.Clamp(from + step, 0, page.Extent.Height - page.Viewport.Height);

            if (to == from)
            {
                return;
            }

            page.Offset = page.Offset.WithY(to);
            shell.Settle();
            var after = Places(shell);

            // Only rows whose top is in view: one that grew above it grows upwards.
            Assert.All(before.Where(place => after.ContainsKey(place.Key) && place.Value >= 0 && place.Value < page.Viewport.Height), place => Assert.Equal(place.Value - (to - from), after[place.Key], 1.0));
        }

        throw new InvalidOperationException("The list has no end.");
    }

    private static Style HighRow(int position) => new(found => found.OfType<ContentPresenter>().PropertyEquals(AutomationProperties.PositionInSetProperty, position)) { Setters = { new Setter(Layoutable.MinHeightProperty, 150d) } };

    private static ItemsControl Rows(RenderedShell shell) => shell.Window.GetVisualDescendants().OfType<ItemsControl>().Single(list => list is { Name: "VariableRows", IsEffectivelyVisible: true });

    private static void Read(RenderedShell shell, FlowDirection reads)
    {
        shell.Window.FlowDirection = reads;
        shell.Settle();
    }

    private static Dictionary<int, double> Places(RenderedShell shell) => Built(shell).ToDictionary(found => found.Index, found => found.Row.TranslatePoint(default, Page(shell))!.Value.Y);

    private static RenderedShell Open(out EnvProjectViewModel project, string? middle = null)
    {
        var shell = new RenderedShell("keypaste-long-project-", vault =>
        {
            var many = new EntryName("services", "Many");
            vault.AddEntry(new VaultEntry { GroupPath = many.GroupPath, Title = many.Title });
            Assert.True(vault.SetFields(many, [.. Enumerable.Range(0, _count).Select(index => new FieldWrite(Key(index), index == _count / 2 && middle is not null ? middle : Value(index)))]));
            Assert.True(vault.AddTag(many, "env:billing"));
        });
        project = shell.OpenProject();
        shell.Settle();
        return shell;
    }

    private static string Key(int index) => string.Create(CultureInfo.InvariantCulture, $"KEY_{index:D3}");

    private static IEnumerable<string> Keys() => Enumerable.Range(0, _count).Select(Key).Append(_last);

    private static string Value(int index) => string.Create(CultureInfo.InvariantCulture, $"demo-{index}");

    private static EnvKeyRow Row(EnvProjectViewModel project, int index) => project.Rows.Single(row => row.Key == Key(index));

    private static ScrollViewer Page(RenderedShell shell) => shell.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(page => page.IsEffectivelyVisible && page.Classes.Contains("item-rows"));

    private static void ScrollTo(RenderedShell shell, double part)
    {
        var page = Page(shell);
        page.Offset = new Vector(0, (page.Extent.Height - page.Viewport.Height) * part);
        shell.Settle();
    }

    private static IEnumerable<RevealedValue> Values(RenderedShell shell) => Built(shell).SelectMany(found => found.Row.GetVisualDescendants().OfType<RevealedValue>().Where(value => value.IsEffectivelyVisible));

    private static string? RowKey(Control focused) => (focused.FindAncestorOfType<FieldRow>(includeSelf: true)?.DataContext as EnvKeyRow)?.Key;

    private static List<(int Index, string Key, FieldRow Row)> Built(RenderedShell shell)
    {
        var keys = Keys().ToList();
        return [.. shell.Window.GetVisualDescendants().OfType<FieldRow>().Where(row => row is { IsEffectivelyVisible: true, DataContext: EnvKeyRow })
            .Select(row => (keys.IndexOf(((EnvKeyRow)row.DataContext!).Key), ((EnvKeyRow)row.DataContext!).Key, row)).OrderBy(found => found.Item1)];
    }

    private sealed class Zoomed : IDisposable
    {
        internal Zoomed(int percent) => InterfaceZoom.Set(percent);

        public void Dispose() => InterfaceZoom.Set(100);
    }
}
