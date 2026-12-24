using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.AlwaysPromptWindowTests;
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
    private static readonly RequesterIdentity _agent = new("Claude Code", null);

    private static ApprovalPrompt Secret(bool offers = true) =>
        ApprovalPrompt.For("claude-code", new EntryName("keypaste-services", ".env.newsletter"), "DATABASE_URL", "Needed to run the newsletter migration.", "claude-code") with
        {
            Identity = _agent,
            OffersAlways = offers,
        };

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

    internal static string Head(Window window) =>
        string.Concat(Descendant<TextBlock>(window, "HeadText").TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()));

    private static T Shown<T>(T window)
        where T : Window
    {
        window.Show();
        WindowInput.Drain();
        return window;
    }

    [Theory]
    [InlineData("claim-changes")]
    [InlineData("claim-table")]
    public Task Each_table_starts_a_card_part_below_the_preceding_line(string part) => HeadlessSession.On(() =>
    {
        Window window = part == "claim-changes"
            ? Shown(new TerminalEditWindow(new TerminalEditViewModel(Edit())))
            : Shown(new SetApprovalWindow(new SetApprovalViewModel(SetPrompt.For(
                "claude-code", "billing-bot", [(new EntryName("work", "db"), "host"), (new EntryName("work", "db"), "password")], "Run the migration."))));
        var table = window.GetVisualDescendants().OfType<BoxedTable>().Single(control => control.Classes.Contains(part));
        var body = Assert.IsType<StackPanel>(table.Parent);
        var preceding = body.Children.TakeWhile(child => child != table).Last(child => child.IsVisible);
        Assert.Equal(new Thickness(0, 12, 0, 0), table.Margin);
        Assert.Equal(preceding.Bounds.Bottom + preceding.Margin.Bottom + 12, table.Bounds.Top);
    });

    [Fact]
    public Task Each_kind_says_who_wants_what_and_only_an_agent_s_card_has_the_mark() => HeadlessSession.On(() =>
    {
        var secret = Shown(new ApprovalWindow(new ApprovalViewModel(Secret())));
        var edit = Shown(new TerminalEditWindow(new TerminalEditViewModel(Edit())));
        var frame = Shown(new FrameTrustWindow(new FrameTrustViewModel(Frame())));

        Assert.Equal("Claude Code wants a secret", Head(secret));
        Assert.Equal("DATABASE_URL", Drawn(secret, "TitleText"));
        Assert.Contains(" wants to change a value", Head(edit), StringComparison.Ordinal);
        Assert.StartsWith("Chrome wants to fill a sign-in frame", Head(frame), StringComparison.Ordinal);

        bool Marked(Window window) => window.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("agent-mark")).IsEffectivelyVisible;
        Assert.Equal((true, false, false), (Marked(secret), Marked(edit), Marked(frame)));
        Assert.All(new Window[] { secret, edit, frame }, window => Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "Esc denies"));

        secret.Close();
        edit.Close();
        frame.Close();
    });

    [Fact]
    public Task No_card_says_trust_and_the_sign_in_frame_card_asks_to_allow() => HeadlessSession.On(() =>
    {
        var frame = Shown(new FrameTrustWindow(new FrameTrustViewModel(Frame())));
        var windows = new Window[]
        {
            frame,
            Shown(new ApprovalWindow(new ApprovalViewModel(Secret()))),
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
    public Task Always_allow_and_its_line_show_only_where_offered() => HeadlessSession.On(() =>
    {
        var offering = Shown(new ApprovalWindow(new ApprovalViewModel(Secret())));
        var not = Shown(new ApprovalWindow(new ApprovalViewModel(Secret(offers: false))));
        var run = Shown(new TerminalEditWindow(new TerminalEditViewModel(Edit())));

        Assert.True(offering.FindControl<Button>("AlwaysAllow")!.IsEffectivelyVisible);
        Assert.True(Descendant<TextBlock>(offering, "AlwaysLine").IsEffectivelyVisible);
        Assert.False(not.FindControl<Button>("AlwaysAllow")!.IsEffectivelyVisible);
        Assert.False(Descendant<TextBlock>(not, "AlwaysLine").IsEffectivelyVisible);
        Assert.Null(run.FindControl<Button>("AlwaysAllow"));
        Assert.False(Descendant<TextBlock>(run, "AlwaysLine").IsEffectivelyVisible);

        offering.Close();
        not.Close();
        run.Close();
    });

    [Fact]
    public Task The_place_and_arrows_show_only_while_others_wait_and_step_the_line() => HeadlessSession.On(() =>
    {
        var model = new ApprovalViewModel(Secret());
        var steps = new List<int>();
        model.StepLine = steps.Add;
        var window = Shown(new ApprovalWindow(model));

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
        var model = new ApprovalViewModel(Secret());
        var dismissed = 0;
        model.Dismiss = () => dismissed++;
        var window = Shown(new ApprovalWindow(model));

        Assert.False(Descendant<Button>(window, "Dismiss").IsEffectivelyVisible);
        model.Withdraw();
        model.Expire("Asked 09:40 · no answer in 45 s");
        WindowInput.Drain();

        Assert.False(window.FindControl<Button>("Deny")!.IsEffectivelyVisible, "an expired card still offered its answers");
        Assert.False(window.FindControl<Button>("AllowOnce")!.IsEffectivelyVisible);
        Assert.False(Descendant<TextBlock>(window, "AlwaysLine").IsEffectivelyVisible);
        Assert.Equal(PromptViewModel.ExpiredText, Descendant<TextBlock>(window, "ExpiredText").Text);
        Assert.Equal("Asked 09:40 · no answer in 45 s", Descendant<TextBlock>(window, "ExpiredDetail").Text);
        var dismiss = Descendant<Button>(window, "Dismiss");
        Assert.True(dismiss.IsEffectivelyVisible);
        dismiss.Command!.Execute(null);
        Assert.Equal(1, dismissed);

        window.Close();
    });

    /// <summary>
    /// A secret's card opens with nothing focused; the first Tab lands on Deny, then Allow once and Always allow, and Details, at the
    /// footer's end, comes last; opening it shows the facts keypaste keeps behind it, and each stop says its name (A53).
    /// </summary>
    [Fact]
    public Task Tab_walks_a_secret_s_card_from_Deny_to_Details_and_Details_opens_its_facts() => HeadlessSession.On(() =>
    {
        var model = new ApprovalViewModel(Secret());
        var window = Shown(new ApprovalWindow(model));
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

        Assert.Equal(["Deny", "Allow once", "Always allow", "Details"], stops);
        Assert.False(window.FindControl<TextBlock>("ToolText")!.IsEffectivelyVisible, "the facts behind Details showed before it opened");
        Tap(window, Avalonia.Input.PhysicalKey.Space);
        Assert.True(model.DetailsOpen);
        Assert.True(window.FindControl<TextBlock>("ToolText")!.IsEffectivelyVisible, "Details opened no facts");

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
        yield return ("a clash", new ClashPickerWindow(new ClashPickerViewModel(Session.ClashPickerTests.AgentPrompt())));
        yield return ("a run's clash", new ClashPickerWindow(new ClashPickerViewModel(Session.ClashPickerTests.RunPrompt())));
        yield return ("a value the vault lacks", new ValuePromptWindow(new ValuePromptViewModel(Session.ValuePromptTests.AgentPrompt(), Keypaste.Desktop.Clipboard.NoClipboard.Instance, new Keypaste.Core.Tests.ManualClock(AppClock.Start))));
        yield return ("another stage's value", new StageReuseWindow(new StageReuseViewModel(Session.ValuePromptTests.Offer())));
        yield return ("a supplied value", new SuppliedValueWindow(new SuppliedValueViewModel(Session.SuppliedValuePromptTests.Prompt())));
        yield return ("a value to save", new SaveValueWindow(new SaveValueViewModel(
            SavePrompt.For("Claude Code", "claude-code", "work/stripe", "STRIPE_KEY", "the new key") with { Creates = true }, Keypaste.Desktop.Clipboard.NoClipboard.Instance, new Keypaste.Core.Tests.ManualClock(AppClock.Start))));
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
    /// On every card, Tab from nothing focused goes to Deny, or first to the value field and its own controls where the card has one,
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

            if (model.OffersDetails)
            {
                expected.Add("DetailsToggle");
            }

            Assert.True(model.OffersDetails == !_noDetails.Contains(name), $"{name}: {(model.OffersDetails ? "offers Details it has no facts for" : "lost its Details, so its facts can't be reached")}");
            var details = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Where(toggle => toggle.IsEffectivelyVisible && (toggle.Name == "DetailsToggle" || toggle.Content as string == "Details")).ToList();
            Assert.True(details.Count == (model.OffersDetails ? 1 : 0), $"{name}: {details.Count} Details shown");
            Assert.All(details, toggle => Assert.True(toggle.Parent is DockPanel footer && footer.Classes.Contains("claim-footer"), $"{name}: Details is in the card's body, not its footer"));
            List<string?> stops = [];

            for (var stop = 0; stop < 12 && !stops.Contains(expected[^1]); stop++)
            {
                Tap(window, Avalonia.Input.PhysicalKey.Tab);
                stops.Add((window.FocusManager?.GetFocusedElement() as Control)?.Name);
            }

            // Before Deny come only a value card's field and its own controls; from Deny on, the answers and then Details.
            var deny = stops.IndexOf("Deny");
            Assert.True(deny >= 0 && stops.Skip(deny).Take(expected.Count).SequenceEqual(expected), $"{name}: Tab went {string.Join(", ", stops)}, not {string.Join(", ", expected)}");
            Assert.True(deny == 0 || window.FindControl<Control>("ValueInput") is { IsEffectivelyVisible: true }, $"{name}: Tab reached {stops[0]} before Deny");
            Assert.True(deny == 0 || stops.Contains("PART_Eye"), $"{name}: the value's eye is no longer a stop");
            window.Close();
        }
    });

    [Fact]
    public Task A_run_command_scrolls_in_place_with_an_always_visible_overflow_bar() => HeadlessSession.On(() =>
    {
        static ValuePromptWindow Command(string command) => new(new ValuePromptViewModel(Session.ValuePromptTests.RunPrompt() with { Command = command },
            Keypaste.Desktop.Clipboard.NoClipboard.Instance, new Keypaste.Core.Tests.ManualClock(AppClock.Start)));

        var shortWindow = Shown(Command("example"));
        var command = string.Join(' ', Enumerable.Repeat("example command argument", 20));
        var window = Shown(Command(command));
        var words = window.FindControl<TextBlock>("BoxText")!;
        var folder = window.FindControl<TextBlock>("BoxFolderText")!;
        var scroller = words.FindAncestorOfType<ScrollViewer>()!;
        Assert.Equal("$ " + command, ControlAutomationPeer.CreatePeerForElement(words)!.GetName());
        Assert.Equal("in ~/code/myapp", ControlAutomationPeer.CreatePeerForElement(folder)!.GetName());
        var model = Assert.IsType<ValuePromptViewModel>(window.DataContext);
        model.Tick(TimeSpan.FromSeconds(30));
        Assert.StartsWith($"Run {command} with a value for STRIPE_KEY?", model.Opening, StringComparison.Ordinal);
        Assert.Equal(54, scroller.Bounds.Height);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        var bar = Assert.Single(scroller.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>(),
            candidate => candidate.Orientation == Avalonia.Layout.Orientation.Vertical);
        Assert.True(bar.IsEffectivelyVisible);
        Assert.False(bar.AllowAutoHide);
        Assert.False(scroller.AllowAutoHide);
        foreach (var name in new[] { "QuestionText", "Deny", "AllowOnce", "SaveStep" })
        {
            Assert.Equal(shortWindow.FindControl<Control>(name)!.TranslatePoint(default, shortWindow),
                window.FindControl<Control>(name)!.TranslatePoint(default, window));
        }

        scroller.ScrollToEnd();
        WindowInput.Drain();
        Assert.True(scroller.Offset.Y > 0);
        Assert.InRange(folder.TranslatePoint(default, scroller)!.Value.Y + folder.Bounds.Height, 0, scroller.Bounds.Height);

        shortWindow.Close();
        window.Close();
    });

    /// <summary>A headline longer than 48 characters is cut to 47 and an ellipsis, so no name a requester gives moves the answers (THREATS T-2).</summary>
    [Fact]
    public Task A_headline_past_48_characters_is_cut_to_48() => HeadlessSession.On(() =>
    {
        var field = new string('K', 60);
        var model = new ApprovalViewModel(ApprovalPrompt.For("claude-code", new EntryName("keypaste-services", ".env.newsletter"), field, "deploy", "claude-code") with { Identity = _agent });
        var window = Shown(new ApprovalWindow(model));

        Assert.Equal(PromptViewModel.HeadlineLength, 48);
        Assert.Equal(new string('K', 47) + "\u2026", model.HeadlineShown);
        Assert.Equal(model.HeadlineShown, window.FindControl<TextBlock>("TitleText")!.Text);

        window.Close();
    });

    /// <summary>
    /// The agent's words wrap in their fixed box and scroll past it, and the scroll bar stays in view while they run past it, so words
    /// beyond the box's two lines never pass unseen; the box keeps its height whatever the words (THREATS T-2).
    /// </summary>
    [Fact]
    public Task A_long_reason_wraps_in_its_fixed_box_and_shows_it_runs_on() => HeadlessSession.On(() =>
    {
        var reason = string.Join(' ', Enumerable.Repeat("Apply migration 0042 to the newsletter database before the launch.", 6));
        var shortWindow = Shown(new ApprovalWindow(new ApprovalViewModel(Secret())));
        var window = Shown(new ApprovalWindow(new ApprovalViewModel(Secret() with { Reason = reason })));
        var text = window.FindControl<TextBlock>("ReasonText")!;
        var scroller = text.FindAncestorOfType<ScrollViewer>()!;

        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.True(text.TextLayout.TextLines.Count > 2, "the reason did not wrap onto more lines than the box shows");
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height + 1, "the reason's box grew with its words, or showed them all");
        Assert.False(scroller.AllowAutoHide, "the scroll bar hides, so nothing shows the words run on");
        Assert.All(scroller.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>(),
            bar => Assert.False(bar.AllowAutoHide, "the reason's own scroll bar hides itself, whatever its scroll viewer says"));
        Assert.True(scroller.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().Any(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible),
            "no scroll bar shows the words run past the box");
        Assert.Equal(shortWindow.FindControl<TextBlock>("ReasonText")!.FindAncestorOfType<Border>()!.Bounds.Height, text.FindAncestorOfType<Border>()!.Bounds.Height);

        shortWindow.Close();
        window.Close();
    });

    /// <summary>
    /// The label over the agent's words keeps "(not verified)" and what keypaste altered or cut whole: beside a name that fits it says the
    /// name; where the name and the rest don't fit one line it drops the name, which the head gives, rather than cutting any of it, and the
    /// label keeps its one line's height (THREATS T-2).
    /// </summary>
    [Fact]
    public Task The_reason_s_label_drops_a_name_that_doesn_t_fit_and_keeps_its_notes() => HeadlessSession.On(() =>
    {
        var name = new string('m', PromptViewModel.AgentLength);
        var plain = Shown(new ApprovalWindow(new ApprovalViewModel(Secret())));
        var prompt = Secret() with { Identity = new RequesterIdentity(name, null), ReasonWasAltered = true, ReasonWasTruncated = true };
        var window = Shown(new ApprovalWindow(new ApprovalViewModel(prompt)));

        static string Drawn(TextBlock label) => string.Concat(label.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()));
        static TextBlock ShownLabel(Window card) => (TextBlock)card.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.FirstFit>().Single(fit => fit.Classes.Contains("claim-label")).Shown!;

        Assert.Equal("Claude Code says (not verified)", Drawn(ShownLabel(plain)));
        Assert.Equal("Their words (not verified) \u00b7 altered by keypaste \u00b7 cut short", Drawn(ShownLabel(window)));
        Assert.Equal($"{name} says (not verified) \u00b7 altered by keypaste \u00b7 cut short", window.FindControl<TextBlock>("SaysText")!.Text);
        Assert.True(ShownLabel(window).TextLayout.Width <= ShownLabel(window).Bounds.Width + 0.5, "the label runs past its box");
        Assert.Equal(0, window.FindControl<TextBlock>("SaysText")!.Opacity);
        static double LabelHeight(Window card) => card.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.FirstFit>().Single(fit => fit.Classes.Contains("claim-label")).Bounds.Height;
        Assert.Equal(LabelHeight(plain), LabelHeight(window));

        plain.Close();
        window.Close();
    });

    /// <summary>
    /// The longest name an agent's card gives it, 16 of the widest letters, moves nothing: on a secret's card and a pick's, what an allow
    /// gives keeps one line, saying "can pass it on" whole and leaving out a name that doesn't fit, so the answers stand where they do
    /// beside a short name (THREATS T-2). What is checked is what the card draws: one line, whole, inside the card and cut by nothing.
    /// </summary>
    [Fact]
    public Task A_16_character_agent_name_leaves_the_answers_where_they_are() => HeadlessSession.On(() =>
    {
        var wide = new RequesterIdentity(new string('W', PromptViewModel.AgentLength), null);
        var plain = Secret() with { Identity = new RequesterIdentity("cc", null) };
        ItemCandidate Candidate(string folder, char id) => new() { Name = new EntryName(folder, "Mail"), Item = new string(id, 32), Title = "Mail", Group = folder, Username = string.Empty, Url = string.Empty };
        var picks = new[] { Candidate("work", 'a'), Candidate("home", 'b') };

        static List<string> Answers(Window card) =>
            [.. card.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.Parent is Avalonia.Controls.Primitives.UniformGrid answers && answers.Classes.Contains("claim-answers"))
                .Select(button => $"{button.Name} {button.TranslatePoint(default, card)}")];

        // The words the card draws for what an allow gives: the one alternative drawn, on one line, every character of it laid out, inside
        // its own box, the card's frame and every ancestor that clips, so a line cut short or drawn past the card's edge fails.
        static string Gives(Window card)
        {
            var frame = card.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("claim"));
            var fit = card.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.FirstFit>().Single(panel => panel.Children.Any(child => child.Name == "ConsequenceText"));
            var drawn = Assert.Single(fit.Children.OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Opacity > 0);
            var line = Assert.Single(drawn.TextLayout.TextLines);
            var words = string.Concat(line.TextRuns.Select(run => run.Text.ToString()));
            Assert.Equal(drawn.Text, words);
            Assert.True(line.Width <= drawn.Bounds.Width + 0.5, $"\"{words}\" is {line.Width:0.#} wide in a box of {drawn.Bounds.Width:0.#}");

            var box = new Rect(drawn.TranslatePoint(default, frame)!.Value, new Size(line.Width, line.Height));
            foreach (var clip in drawn.GetVisualAncestors().OfType<Visual>().TakeWhile(ancestor => !ReferenceEquals(ancestor, frame)).Where(ancestor => ancestor.ClipToBounds).Append(frame))
            {
                var room = new Rect(clip.TranslatePoint(default, frame)!.Value, clip.Bounds.Size);
                Assert.True(room.Contains(box), $"\"{words}\" at {box} is cut by {clip.GetType().Name} at {room}");
            }

            return words;
        }

        foreach (var (shortCard, wideCard) in new (Window, Window)[]
        {
            (Shown(new ApprovalWindow(new ApprovalViewModel(plain))), Shown(new ApprovalWindow(new ApprovalViewModel(plain with { Identity = wide })))),
            (Shown(new ItemPickWindow(new ItemPickViewModel(plain with { Candidates = picks }))), Shown(new ItemPickWindow(new ItemPickViewModel(plain with { Identity = wide, Candidates = picks })))),
        })
        {
            Assert.Single(wideCard.FindControl<TextBlock>("ConsequenceText")!.TextLayout.TextLines);
            Assert.Equal(Answers(shortCard), Answers(wideCard));
            Assert.EndsWith("can pass it on", Gives(wideCard), StringComparison.Ordinal);
            shortCard.Close();
            wideCard.Close();
        }
    });

    /// <summary>
    /// Two items alike in folder, title and username, differing only by site, read apart on the card itself: the site gives way at its
    /// start, so its end, where they differ, is drawn; pointing at a row shows all of it.
    /// </summary>
    [Fact]
    public Task Pick_rows_alike_but_for_their_site_draw_the_end_of_each_site() => HeadlessSession.On(() =>
    {
        ItemCandidate Candidate(string site, char id) => new()
        {
            Name = new EntryName("services", "Mail"),
            Item = new string(id, 32),
            Title = "Mail",
            Group = "services",
            Username = "alex@example.com",
            Url = site,
        };
        var prompt = Secret() with { Candidates = [Candidate("https://mail.example.com/accounts/work", 'a'), Candidate("https://mail.example.com/accounts/home", 'b')] };
        var window = Shown(new ItemPickWindow(new ItemPickViewModel(prompt)));

        var sites = window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.Classes.Contains("site"))
            .Select(block => string.Concat(block.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString()))).ToList();
        var tips = window.GetVisualDescendants().OfType<DockPanel>().Where(row => row.Classes.Contains("claim-option"))
            .Select(row => Avalonia.Controls.ToolTip.GetTip(row) as string).ToList();

        Assert.Equal(2, sites.Count);
        Assert.EndsWith("/work", sites[0], StringComparison.Ordinal);
        Assert.EndsWith("/home", sites[1], StringComparison.Ordinal);
        Assert.Contains("https://mail.example.com/accounts/work", tips[0], StringComparison.Ordinal);

        window.Close();
    });

    /// <summary>
    /// A pick's rows tell same-named items apart by their folder and title, whole, however long the username and site at their end;
    /// two items alike but for their folder read apart.
    /// </summary>
    [Fact]
    public Task A_pick_row_keeps_its_folder_and_title_whole_beside_a_long_site() => HeadlessSession.On(() =>
    {
        const string site = "https://mail.example.com/accounts/very/long/path/to/the/login/page?x=1";
        ItemCandidate Candidate(string folder, char id) => new()
        {
            Name = new EntryName(folder, "Mail"),
            Item = new string(id, 32),
            Title = "Mail",
            Group = folder,
            Username = "alex@example.com",
            Url = site,
        };
        var prompt = Secret() with { Candidates = [Candidate("work", 'a'), Candidate("home", 'b')] };
        var window = Shown(new ItemPickWindow(new ItemPickViewModel(prompt)));

        var titles = window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.Classes.Contains("claim-option-text"))
            .Select(block => string.Concat(block.TextLayout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.Text.ToString())))
            .ToList();

        Assert.Equal(["work \u203A Mail", "home \u203A Mail"], titles);

        window.Close();
    });
}
