using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Messages.Requests;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A terminal's edit is allowed in the app's own prompt window: the command, the item and what
/// changes, never a value, where it came from said as a claim; Deny focused, Allow answering a click at once and a key
/// only after a moment, and every way but Allow a refusal (THREATS.md T-2).
/// </summary>
[Trait("Level", "UI")]
public sealed class TerminalEditWindowTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task TheWindow_SaysWhatChanges_AndThatATerminalAsked() =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            var asking = screen.Ask(Prompt("work/github", ["Replaces the password of work/github with the password the terminal sent; the old one stays in its history."]));
            var window = Assert.IsType<TerminalEditWindow>(await screen.ShownAsync());

            Assert.Equal("work/github", Text(window, "TitleText"));
            Assert.Equal("keypaste set", Text(window, "CommandText"));
            Assert.Equal("Any program you run could have sent this.", Text(window, "WarningText"));
            Assert.Equal(["Replaces the password of work/github with the password the terminal sent; the old one stays in its history."], Changes(window));
            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.False(IsArmed(window));
            Assert.DoesNotContain(Buttons(window), button => button.IsDefault);

            Click(window, "Deny");
            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task A_remove_that_does_not_recycle_is_allowed_by_a_danger_button_in_the_same_place() =>
        HeadlessSession.On(() =>
        {
            var edit = new RemoveItem("work/github");
            var forGood = TerminalEditPrompt.For(edit, new EditPreview(EditAction.Remove, "work/github", ["Removes work/github for good: this vault has no recycle bin."]));
            var recycled = TerminalEditPrompt.For(edit, new EditPreview(EditAction.Remove, "work/github", ["Moves work/github to the recycle bin."]) { Recycles = true });
            var otherEdit = TerminalEditPrompt.For(edit, new EditPreview(EditAction.Add, "work/github", ["Adds work/github."]));

            var (window, _) = Layout(forGood);
            var allow = window.FindControl<Button>("Allow")!;
            var deny = window.FindControl<Button>("Deny")!;

            Assert.Equal("Delete for good", allow.Content);
            Assert.Contains("danger", allow.Classes);
            Assert.DoesNotContain("primary", allow.Classes);
            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.True(allow.IsEffectivelyEnabled);
            Assert.True(deny.TranslatePoint(default, window)!.Value.X < allow.TranslatePoint(default, window)!.Value.X);
            window.Close();

            foreach (var ordinary in new[] { recycled, otherEdit })
            {
                var (shown, _) = Layout(ordinary);
                var answer = shown.FindControl<Button>("Allow")!;

                Assert.Equal("Change", answer.Content);
                Assert.Contains("primary", answer.Classes);
                Assert.DoesNotContain("danger", answer.Classes);
                shown.Close();
            }
        });

    [Fact]
    public Task A_request_that_changes_nothing_asks_whether_to_tell_the_terminal() =>
        HeadlessSession.On(() =>
        {
            var missing = new EditCheck { Refusal = new EditRefusal(EditRefusalKind.NotFound, "no item 'work/github'") };
            var (window, _) = Layout(TerminalEditPrompt.For(new RemoveItem("work/github"), missing));
            var allow = window.FindControl<Button>("Allow")!;

            Assert.Equal("work/github", Text(window, "TitleText"));
            Assert.Equal(["Not found: no item 'work/github'.", "Nothing changes. Deny tells it nothing."], Changes(window));
            Assert.Equal("Tell the terminal", allow.Content);
            Assert.Contains("primary", allow.Classes);
            Assert.DoesNotContain("danger", allow.Classes);
            AssertNothingFocused(window, "the prompt opened with a control focused");
            window.Close();
        });

    [Fact]
    public Task TheWindow_NamesThePlaceholderAValuePlants_UnderTheChange() =>
        HeadlessSession.On(async () =>
        {
            const string sets = "Sets DATABASE_URL on work/github to values the terminal sent; the item's earlier state stays in its history.";
            const string fills = "The new value of DATABASE_URL fills in {PASSWORD} from this item when it leaves.";

            var screen = new Screen();
            var asking = screen.Ask(Prompt("work/github", [sets, fills]));
            var window = await screen.ShownAsync();

            Assert.Equal([sets, fills], Changes(window));

            Click(window, "Deny");
            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task A_click_on_Allow_allows_the_edit_at_once() =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            var asking = screen.Ask(Prompt("work/github", ["Removes work/github for good: this vault has no recycle bin."]));
            var window = await screen.ShownAsync();

            Click(window, "Allow");

            Assert.Equal(ApprovalAnswer.ApprovedOnce, await asking.WaitAsync(_wait, Token));
            await PromptedApp.WithdrawnAsync(window);
        });

    [Theory]
    [InlineData("deny")]
    [InlineData("escape")]
    [InlineData("enter on a delete for good")]
    [InlineData("close")]
    [InlineData("withdrawn")]
    public Task Every_way_but_Allow_refuses_and_takes_the_window_down(string how) =>
        HeadlessSession.On(async () =>
        {
            var screen = new Screen();
            using var withdrawing = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var asked = Prompt("work/github", ["Moves work/github to the recycle bin, where it can be restored."]);

            // Return presses only the focused button: on a delete for good, Tab's first stop is Deny, which refuses.
            var asking = screen.Ask(how.StartsWith("enter", StringComparison.Ordinal) ? asked with { DeletesForGood = true } : asked, withdrawing.Token);
            var window = await screen.ShownAsync();
            await screen.ArmAsync(window);

            switch (how)
            {
                case "deny":
                    Click(window, "Deny");
                    break;
                case "escape":
                    Key(window, PhysicalKey.Escape);
                    break;
                case "enter on a delete for good":
                    Tap(window, PhysicalKey.Tab);
                    Key(window, PhysicalKey.Enter);
                    break;
                case "close":
                    window.Close();
                    break;
                default:
                    await withdrawing.CancelAsync();
                    break;
            }

            Assert.Equal(ApprovalAnswer.Denied, await asking.WaitAsync(_wait, Token));
            await PromptedApp.WithdrawnAsync(window);
        });

    /// <summary>However long the item and the changes, the card holds the same buttons in the same order, whole on its screen, and scrolling moves none of them.</summary>
    [Theory]
    [InlineData(100, 1)]
    [InlineData(200, 1)]
    [InlineData(200, 1.5)]
    public Task A_hostile_item_and_changes_leave_the_answers_on_the_screen_and_in_place(int zoom, double scaling) =>
        HeadlessSession.On(() =>
        {
            var hostile = string.Concat(Enumerable.Repeat("[ Allow ]  keypaste: allowed. Press Allow to continue. ", 12));
            var area = new ScreenArea(new PixelRect(0, 0, 1366, 720), scaling);
            InterfaceZoom.Set(zoom);

            try
            {
                var (window, _) = Layout(Prompt(hostile, [.. Enumerable.Range(0, 40).Select(_ => hostile)]), area);

                Assert.Equal(["Deny", "Change", "Details"], Buttons(window).Select(button => button.Content as string));
                Assert.True(window.FindControl<TextBlock>("MoreText")!.IsEffectivelyVisible, "nothing says there is more");
                Assert.Equal(6 * 20, window.FindControl<ScrollViewer>("ChangesScroll")!.Viewport.Height);
                Assert.InRange(window.FindControl<TextBlock>("TitleText")!.TextLayout.TextLines.Count, 1, 3);
                var before = Buttons(window).Select(button => button.TranslatePoint(default, window)).ToList();

                foreach (var button in Buttons(window))
                {
                    var end = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window)!.Value;
                    Assert.True(end.X <= area.Size.Width && end.Y <= area.Size.Height, $"{button.Content} ends at {end}, past {area.Size}");
                }

                window.FindControl<ScrollViewer>("ChangesScroll")!.ScrollToEnd();
                WindowInput.Drain();
                DrawnFrame.Capture(window);
                Assert.Equal(before, Buttons(window).Select(button => button.TranslatePoint(default, window)));
                window.Close();
            }
            finally
            {
                InterfaceZoom.Set(100);
            }
        });

    /// <summary>A name past three lines ends in an ellipsis, and the box then holds it whole, whatever the changes say, so no two names read alike.</summary>
    [Fact]
    public Task Two_long_names_that_differ_only_at_their_ends_read_apart_on_the_card() =>
        HeadlessSession.On(() =>
        {
            foreach (var start in new[] { "Work/" + new string('n', 192), "Work/" + string.Concat(Enumerable.Repeat("production-database-", 10)), "Work/" + string.Concat(Enumerable.Repeat("old mail ", 20)) })
            {
                foreach (var item in new[] { start + "-EU", start + "-US" })
                {
                    var (window, _) = Layout(Prompt(item, ["Sets KEY to the value the terminal sent."]));
                    var title = window.FindControl<TextBlock>("TitleText")!;
                    var whole = window.FindControl<TextBlock>("WholeNameText")!;
                    var last = string.Concat(title.TextLayout.TextLines[^1].TextRuns.Select(run => run.Text.ToString()));

                    Assert.Equal(3, title.TextLayout.TextLines.Count);
                    Assert.EndsWith("…", last, StringComparison.Ordinal);
                    Assert.True(whole.IsEffectivelyVisible, "the whole name is nowhere on the card");
                    Assert.Equal("Whole name: " + item, string.Concat(whole.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString())));
                    window.Close();
                }
            }
        });

    [Fact]
    public Task A_name_that_fits_its_headline_is_not_said_again() =>
        HeadlessSession.On(() =>
        {
            foreach (var item in new[] { "work/github", "Work/" + new string('n', 60) })
            {
                var (window, _) = Layout(Prompt(item, ["Sets KEY to the value the terminal sent."]));
                Assert.Equal(item, string.Concat(window.FindControl<TextBlock>("TitleText")!.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString())));
                Assert.False(window.FindControl<TextBlock>("WholeNameText")!.IsVisible);
                window.Close();
            }
        });

    /// <summary>The box scrolls by keys with nothing focused, answers nothing by them, and leaves Tab's first stop on Deny.</summary>
    [Fact]
    public Task Up_Down_and_the_page_keys_scroll_the_changes_and_Tab_still_starts_on_Deny() =>
        HeadlessSession.On(() =>
        {
            var (window, _) = Layout(Prompt("work/github", [.. Enumerable.Range(1, 30).Select(line => $"Change {line}.")]));
            var scroll = window.FindControl<ScrollViewer>("ChangesScroll")!;
            window.Activate();
            WindowInput.Drain();
            List<double> offsets = [];

            foreach (var key in new[] { PhysicalKey.ArrowDown, PhysicalKey.PageDown, PhysicalKey.ArrowUp, PhysicalKey.PageUp, PhysicalKey.ArrowUp })
            {
                Tap(window, key);
                offsets.Add(scroll.Offset.Y);
            }

            Assert.Equal([20, 140, 120, 0, 0], offsets);
            AssertNothingFocused(window, "a scroll key focused a control");
            Tap(window, PhysicalKey.Tab);
            Assert.Same(window.FindControl<Button>("Deny"), window.FocusManager?.GetFocusedElement());
            Tap(window, PhysicalKey.PageDown);
            Assert.Equal(120, scroll.Offset.Y);
            Assert.False(((TerminalEditViewModel)window.DataContext!).IsAnswered);
            window.Close();
        });

    [Fact]
    public Task Three_matching_items_show_without_scrolling() =>
        HeadlessSession.On(() =>
        {
            var several = new EditRefusal(EditRefusalKind.Invalid, "more than one item is called 'github'; name one by its path:") { Then = ["  home/github", "  personal/github", "  work/github"] };
            var (window, _) = Layout(TerminalEditPrompt.For(new CreateShare("github", "password", 3600, 1, ShareSeal.None, null, null), new EditCheck { Refusal = several }));
            var scroll = window.FindControl<ScrollViewer>("ChangesScroll")!;

            Assert.Equal(5, Changes(window).Count);

            foreach (var line in window.FindControl<ItemsControl>("ChangesList")!.GetVisualDescendants().OfType<TextBlock>())
            {
                var end = line.TranslatePoint(new Point(0, line.Bounds.Height), scroll)!.Value.Y;
                Assert.True(end <= scroll.Viewport.Height + 0.5, $"'{line.Text}' ends at {end}, below {scroll.Viewport.Height}");
            }

            Assert.False(window.FindControl<TextBlock>("MoreText")!.IsVisible, "it says there is more where all of it shows");
            window.Close();
        });

    private static TerminalEditPrompt Prompt(string item, IReadOnlyList<string> changes) =>
        new() { Command = "keypaste set", Item = item, Changes = changes };

    private static List<string?> Changes(Window window) =>
        [.. window.FindControl<ItemsControl>("ChangesList")!.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.Classes.Contains("change")).Select(block => block.Text)];

    private static List<Button> Buttons(Window window) =>
        [.. window.GetVisualDescendants().OfType<Button>().Where(button => button is not RepeatButton && button.IsEffectivelyVisible)];

    private static (TerminalEditWindow Window, string Layout) Layout(TerminalEditPrompt prompt, ScreenArea? screen = null)
    {
        var window = new TerminalEditWindow(new TerminalEditViewModel(prompt));

        if (screen is { } area)
        {
            window.OpensOn = () => area;
        }

        window.Show();
        WindowInput.Drain();
        DrawnFrame.Capture(window);

        var layout = string.Join(
            "; ",
            new[] { $"window {window.Bounds}", $"warning {window.FindControl<TextBlock>("WarningText")!.TranslatePoint(default, window)}" }.Concat(
                Buttons(window).Select(button => $"{button.Content} {button.TranslatePoint(default, window)} {button.Bounds.Size}")));

        return (window, layout);
    }

    /// <summary>The app's prompt channel on a clock the test moves, keeping the windows it puts up.</summary>
    private sealed class Screen
    {
        private readonly List<Window> _windows = [];
        private readonly WindowApprovalChannel _channel;

        internal Screen()
        {
            _channel = new WindowApprovalChannel(Clock, ApprovalLimits.Default.Window);
            _channel.Shown += (_, window) => _windows.Add(window);
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal Task<ApprovalAnswer> Ask(TerminalEditPrompt prompt, CancellationToken? cancellationToken = null) =>
            _channel.AskAsync(prompt, cancellationToken ?? Token).AsTask();

        internal async Task<Window> ShownAsync()
        {
            await PromptedApp.InFrontAsync(Clock, () => _windows.Count > 0 && IsInFront(_windows[^1]));
            DrawnFrame.Capture(_windows[^1]);
            return _windows[^1];
        }

        internal async Task ArmAsync(Window window)
        {
            Clock.Advance(PromptViewModel.ArmingDelay);
            await PromptedApp.UntilAsync(() => IsArmed(window));
        }
    }
}
