using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Views.Cards;

/// <summary>
/// Every card is one frame: its head says "&lt;who&gt; wants to &lt;verb&gt;" with the agent mark only on an agent's card, no card says
/// trust, the waiting line's place and arrows show only while others wait, and an expired card shows that nothing was given,
/// with Dismiss in place of its answers.
/// </summary>
[Trait("Level", "UI")]
public sealed class CardFrameTests
{
    private static FrameTrustPrompt Frame() => new()
    {
        Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
        Pairing = "Chrome on work laptop",
        Top = "www.icloud.com",
        Frame = "idmsa.apple.com",
    };

    private static TerminalEditPrompt Edit() => new()
    {
        Command = "keypaste set",
        Item = "NEWSLETTER_FROM",
        Changes = ["Replaces the value of NEWSLETTER_FROM with the value the terminal sent; the old one stays in its history."],
    };

    /// <summary>A named control inside a card's head or foot, which keep names of their own.</summary>
    internal static T Descendant<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    internal static string Head(Window window) =>
        string.Concat(Descendant<TextBlock>(window, "HeadText").TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()));

    private static T Shown<T>(T window)
        where T : Window
    {
        window.Show();
        WindowInput.Drain();
        return window;
    }

    [Fact]
    public Task A_change_s_table_starts_a_card_part_below_the_preceding_line() => HeadlessSession.On(() =>
    {
        var window = Shown(new TerminalEditWindow(new TerminalEditViewModel(Edit())));
        var table = window.GetVisualDescendants().OfType<BoxedTable>().Single(control => control.Classes.Contains("claim-changes"));
        var body = Assert.IsType<StackPanel>(table.Parent);
        var preceding = body.Children.TakeWhile(child => child != table).Last(child => child.IsVisible);
        Assert.Equal(new Thickness(0, 12, 0, 0), table.Margin);
        Assert.Equal(preceding.Bounds.Bottom + preceding.Margin.Bottom + 12, table.Bounds.Top);
        window.Close();
    });

    [Fact]
    public Task Each_kind_says_who_wants_what() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var agent = Shown(new AgentCardWindow(on.Card(on.Migrate())));
        var edit = Shown(new TerminalEditWindow(new TerminalEditViewModel(Edit())));
        var frame = Shown(new FrameTrustWindow(new FrameTrustViewModel(Frame())));

        Assert.Equal(("Claude Code", "Any program can use this name"), (Head(agent), Descendant<TextBlock>(agent, "HeadMaker").Text));
        Assert.Contains(" wants to change a value", Head(edit), StringComparison.Ordinal);
        Assert.StartsWith("Chrome wants to fill a sign-in frame", Head(frame), StringComparison.Ordinal);
        Assert.All(new Window[] { agent, edit, frame }, window => Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "Esc denies"));

        agent.Close();
        edit.Close();
        frame.Close();
    });

    [Fact]
    public Task No_card_says_trust_and_the_sign_in_frame_card_asks_to_allow() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var frame = Shown(new FrameTrustWindow(new FrameTrustViewModel(Frame())));
        var windows = new Window[]
        {
            frame,
            Shown(new AgentCardWindow(on.Card(on.Migrate()))),
            Shown(new TerminalEditWindow(new TerminalEditViewModel(Edit()))),
        };

        Assert.Equal("Allow sign-in from idmsa.apple.com on www.icloud.com?", Text(frame, "QuestionText"));
        Assert.Equal("Allow", frame.FindControl<Button>("Allow")!.Content);

        foreach (var window in windows)
        {
            var words = window.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).Concat(window.GetVisualDescendants().OfType<Button>().Select(button => button.Content as string)).Append(window.Title);
            Assert.DoesNotContain(words, word => word?.Contains("trust", StringComparison.OrdinalIgnoreCase) == true);
            window.Close();
        }
    });

    [Fact]
    public Task The_place_and_arrows_show_only_while_others_wait_and_step_the_line() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var model = on.Card(on.Migrate());
        var steps = new List<int>();
        model.StepLine = steps.Add;
        var window = Shown(new AgentCardWindow(model));

        Assert.False(Descendant<Button>(window, "Previous").IsEffectivelyVisible);
        Assert.False(Descendant<Button>(window, "Next").IsEffectivelyVisible);

        model.InLine(2, 3);
        WindowInput.Drain();

        Assert.Equal("2 of 3", Descendant<TextBlock>(window, "Place").Text);
        Assert.True(Descendant<Button>(window, "Previous").IsEffectivelyVisible);
        Assert.Equal("Previous request", Avalonia.Automation.AutomationProperties.GetName(Descendant<Button>(window, "Previous")));
        Assert.Equal("Next request", Avalonia.Automation.AutomationProperties.GetName(Descendant<Button>(window, "Next")));
        Descendant<Button>(window, "Previous").Command!.Execute(null);
        Descendant<Button>(window, "Next").Command!.Execute(null);
        Assert.Equal([-1, 1], steps);

        window.Close();
    });

    [Fact]
    public Task An_expired_card_says_nothing_was_given_and_offers_Dismiss_in_place_of_its_answers() => HeadlessSession.On(() =>
    {
        var model = new TerminalEditViewModel(Edit());
        var dismissed = 0;
        model.Dismiss = () => dismissed++;
        var window = Shown(new TerminalEditWindow(model));

        Assert.False(Descendant<Button>(window, "Dismiss").IsEffectivelyVisible);
        model.Withdraw();
        model.Expire("Asked 09:40 · no answer in 45 s");
        WindowInput.Drain();

        Assert.False(window.FindControl<Button>("Deny")!.IsEffectivelyVisible, "an expired card still offered its answers");
        Assert.False(window.FindControl<Button>("Allow")!.IsEffectivelyVisible);
        Assert.Equal(PromptViewModel.ExpiredText, Descendant<TextBlock>(window, "ExpiredText").Text);
        Assert.Equal("Asked 09:40 · no answer in 45 s", Descendant<TextBlock>(window, "ExpiredDetail").Text);
        var dismiss = Descendant<Button>(window, "Dismiss");
        Assert.True(dismiss.IsEffectivelyVisible);
        dismiss.Command!.Execute(null);
        Assert.Equal(1, dismissed);

        window.Close();
    });

    /// <summary>
    /// An agent's card opens with nothing focused; the first Tab lands on Deny, then Allow once, and Details, at the
    /// footer's end, comes last; opening it shows the facts keypaste keeps behind it, and each stop says its name (A53).
    /// </summary>
    [Fact]
    public Task Tab_walks_an_agent_s_card_from_Deny_to_Details_and_Details_opens_its_facts() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var model = on.Card(on.Migrate() with { Folder = "~/code/newsletter" });
        var window = Shown(new AgentCardWindow(model));
        window.Activate();
        WindowInput.Drain();
        model.Arm();

        AssertNothingFocused(window, "the card opened with a control focused");
        List<string?> stops = [];

        for (var stop = 0; stop < 4; stop++)
        {
            Tap(window, Avalonia.Input.PhysicalKey.Tab);
            var focused = window.FocusManager?.GetFocusedElement() as Control;
            stops.Add(focused is null ? null : Avalonia.Automation.AutomationProperties.GetName(focused) is { Length: > 0 } name ? name : (focused as ContentControl)?.Content as string);
        }

        Assert.Equal(["Deny", "Allow", "Configure access", "Details"], stops);
        Assert.False(window.FindControl<Control>("Details")!.IsEffectivelyVisible, "the facts behind Details showed before it opened");
        Tap(window, Avalonia.Input.PhysicalKey.Space);
        Assert.True(model.DetailsOpen);
        Assert.True(window.FindControl<Control>("Details")!.IsEffectivelyVisible, "Details opened no facts");

        window.Close();
    });

    // The cards that keep no facts behind Details; every other card must offer it.
    private static readonly HashSet<string> _noDetails = ["a sign-in frame's trust", "a login to update"];

    [Fact]
    public Task Saved_logins_are_named_single_line_choices_and_scroll_without_picking_one() => HeadlessSession.On(() =>
    {
        var model = new LoginChoiceViewModel(new LoginChoicePrompt
        {
            Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
            Site = "example.com",
            Username = "sam",
            Logins = [.. Enumerable.Range(1, 8).Select(i => new LoginChoice(new string((char)('a' + i), 32), "Mail", "sam", AppClock.Start, $"Folder {i}"))],
        });
        var window = Shown(new LoginChoiceWindow(model));
        var logins = Descendant<ListBox>(window, "Logins");
        Assert.Null(model.Picked);
        Assert.False(model.AllowOnceCommand.CanExecute(null));
        Assert.Equal(170, logins.Bounds.Height);
        logins.ScrollIntoView(model.Rows[^1]);
        WindowInput.Drain();
        var choice = Assert.IsType<ListBoxItem>(logins.ContainerFromItem(model.Rows[^1]));
        Assert.Equal(34, choice.Bounds.Height);
        Assert.Equal(model.Rows[^1].Spoken, Avalonia.Automation.AutomationProperties.GetName(choice));
        Assert.True(choice.Focusable);
        Assert.Null(logins.SelectedItem);
        logins.SelectedItem = model.Rows[^1];
        Assert.Same(model.Rows[^1], model.Picked);
        Assert.False(model.IsAnswered);
        window.Close();
    });

    /// <summary>Every card a request raises, each with its view model, for the checks every card answers to.</summary>
    internal static IEnumerable<(string Name, Window Window)> EveryCard()
    {
        foreach (var card in Session.PlainWordsTests.Prompts())
        {
            yield return card;
        }

#pragma warning disable CA2000 // Each window disposes of its view model as it closes.
        yield return ("a login to update", new LoginChoiceWindow(new LoginChoiceViewModel(new LoginChoicePrompt
        {
            Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
            Site = "github.com",
            Username = "dana",
            Logins = [new LoginChoice("0123456789abcdef0123456789abcdef", "GitHub", "dana", null, "Work"), new LoginChoice("fedcba9876543210fedcba9876543210", "GitHub personal", string.Empty, null, string.Empty)],
        })));
#pragma warning restore CA2000
    }

    /// <summary>
    /// On every card, Tab from nothing focused goes to Deny, or No where neither answer is safe, or first to the value field and its own controls where the card has one,
    /// then the answers in their row, then Details, in the footer where the card keeps facts behind it.
    /// </summary>
    [Fact]
    public Task Every_card_s_Tab_reaches_Deny_then_its_answers_then_Details() => HeadlessSession.On(() =>
    {
        foreach (var (name, window) in EveryCard())
        {
            var model = (PromptViewModel)window.DataContext!;
            Shown(window);
            window.Activate();
            WindowInput.Drain();
            model.Arm();
            WindowInput.Drain();

            var answers = window.GetVisualDescendants().OfType<Panel>().First(panel => panel.Classes.Contains("claim-answers") || panel.Classes.Contains("claim-answers-natural"))
                .Children.OfType<Button>().Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).Select(button => button.Name).ToList();
            List<string?> expected = [.. answers];

            expected.AddRange(window.GetVisualDescendants().OfType<FootLine>().SelectMany(foot => foot.GetVisualDescendants().OfType<Button>())
                .Where(link => link is not Avalonia.Controls.Primitives.ToggleButton && link.IsEffectivelyVisible).Select(link => link.Name));

            if (model.OffersDetails)
            {
                expected.Add("DetailsToggle");
            }

            Assert.True(model is AgentCardViewModel || model.OffersDetails == !_noDetails.Contains(name), $"{name}: {(model.OffersDetails ? "offers Details it has no facts for" : "lost its Details, so its facts can't be reached")}");
            var details = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Where(toggle => toggle.IsEffectivelyVisible && (toggle.Name == "DetailsToggle" || toggle.Content as string == "Details")).ToList();
            Assert.True(details.Count == (model.OffersDetails ? 1 : 0), $"{name}: {details.Count} Details shown");
            Assert.All(details, toggle => Assert.True(toggle.Parent is FootLine || (toggle.Parent is DockPanel footer && footer.Classes.Contains("claim-footer")), $"{name}: Details is in the card's body, not its footer"));
            List<string?> stops = [];

            for (var stop = 0; stop < 12 && !stops.Contains(expected[^1]); stop++)
            {
                Tap(window, Avalonia.Input.PhysicalKey.Tab);
                stops.Add((window.FocusManager?.GetFocusedElement() as Control)?.Name);
            }

            // Before the first answer come only a value card's field and its own controls; from Deny on, the answers and then Details.
            var deny = stops.IndexOf(model is ToolQuestionViewModel ? "No" : "Deny");
            Assert.True(deny >= 0 && stops.Skip(deny).Take(expected.Count).SequenceEqual(expected), $"{name}: Tab went {string.Join(", ", stops)}, not {string.Join(", ", expected)}");
            Assert.True(deny == 0 || window.FindControl<Control>("ValueInput") is { IsEffectivelyVisible: true }, $"{name}: Tab reached {stops[0]} before Deny");
            Assert.True(deny == 0 || stops.Contains("PART_Eye"), $"{name}: the value's eye is no longer a stop");
            window.Close();
        }
    });

    [Fact]
    public Task A_long_site_on_the_sign_in_frame_card_wraps_and_shows_whole() => HeadlessSession.On(() =>
    {
        const string site = "accounts.google.com.signin.oauth.identifier.continue.session.evil.example";
        var window = Shown(new FrameTrustWindow(new FrameTrustViewModel(Frame() with { Frame = site, Top = site })));

        foreach (var name in (string[])["FrameText", "TopText"])
        {
            var lines = window.FindControl<TextBlock>(name)!.TextLayout.TextLines;
            Assert.Equal(site, string.Concat(lines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString())));
        }

        window.Close();
    });

    /// <summary>A headline longer than 48 characters is cut to 47 and an ellipsis, so no name a requester gives moves the answers (THREATS T-2); a terminal's card alone wraps its item, to three lines.</summary>
    [Fact]
    public Task A_headline_past_48_characters_is_cut_to_48() => HeadlessSession.On(() =>
    {
        var model = new FrameTrustViewModel(Frame() with { Frame = new string('K', 60) });
        var window = Shown(new FrameTrustWindow(model));

        Assert.Equal(PromptViewModel.HeadlineLength, 48);
        Assert.Equal(new string('K', 47) + "\u2026", model.HeadlineShown);
        Assert.Equal(model.HeadlineShown, window.FindControl<TextBlock>("TitleText")!.Text);

        window.Close();
    });

    /// <summary>
    /// The agent's words wrap in their box of two lines and scroll past it, and the scroll bar stays in view while they run past it, so words
    /// beyond them never pass unseen (THREATS T-2).
    /// </summary>
    [Fact]
    public Task A_long_reason_wraps_in_its_box_and_shows_it_runs_on() => HeadlessSession.On(() =>
    {
        using AgentCardSample on = new();
        var window = Shown(new AgentCardWindow(on.Card(on.Migrate() with { Reason = string.Join(' ', Enumerable.Repeat("Apply migration 0042 to the newsletter database before the launch.", 6)) })));
        var text = window.FindControl<TextBlock>("ReasonText")!;
        var scroller = window.FindControl<ScrollViewer>("Said")!;

        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.True(text.TextLayout.TextLines.Count > 2, "the reason did not wrap onto more lines than the box shows");
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height + 1, "the reason's box grew with its words, or showed them all");
        AssertShowsTheAppsBar(scroller, barsHide: true);
        window.Close();
    });

    /// <summary>Each box of a card that scrolls has the app's own bar, wide only where the system keeps bars in view, always drawn and clear of the words.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_box_that_scrolls_shows_the_apps_bar_beside_its_words(bool barsHide) => HeadlessSession.On(() =>
    {
        var app = (App)Application.Current!;
        app.ScrollBarsAutoHide = barsHide;

        try
        {
            using AgentCardSample on = new();
            var card = on.Card(on.ReadLong(6, 60) with { Reason = string.Join(' ', Enumerable.Repeat("Apply migration 0042 before the launch.", 9)) });
            card.DetailsOpen = true;
            var agent = Shown(new AgentCardWindow(card));
            var edit = Shown(new TerminalEditWindow(new TerminalEditViewModel(Edit() with { Changes = [.. Enumerable.Repeat(Edit().Changes[0], 4)] })));

            AssertShowsTheAppsBar(agent.FindControl<ScrollViewer>("Said")!, barsHide);
            AssertShowsTheAppsBar(agent.FindControl<ScrollViewer>("Details")!, barsHide);
            AssertShowsTheAppsBar(edit.FindControl<ItemsControl>("ChangesList")!.FindAncestorOfType<ScrollViewer>()!, barsHide);
            agent.Close();
            edit.Close();
        }
        finally
        {
            app.ScrollBarsAutoHide = true;
        }
    });

    private static void AssertShowsTheAppsBar(ScrollViewer box, bool barsHide)
    {
        Assert.True(box.Extent.Height > box.Viewport.Height + 1, "nothing runs past the box");
        var bar = box.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Vertical);
        Assert.Equal((barsHide, !barsHide), (bar.AllowAutoHide, bar.IsExpanded));
        Assert.True(bar.IsEffectivelyVisible && bar.Opacity == 1, "nothing shows the words run on");
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        Assert.True(thumb.IsEffectivelyVisible && thumb.Opacity == 1 && thumb.Bounds is { Width: > 0, Height: > 0 }, "the bar's thumb isn't drawn");
        var left = bar.TranslatePoint(default, box)!.Value.X;
        Assert.All(box.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible), text =>
            Assert.True(text.TranslatePoint(new Point(text.Bounds.Width, 0), box)!.Value.X <= left, $"the bar covers {text.Text}"));
    }
}
