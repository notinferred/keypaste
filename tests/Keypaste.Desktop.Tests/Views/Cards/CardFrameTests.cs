using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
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
        Assert.True(scroller.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().Any(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible),
            "no scroll bar shows the words run past the box");
        Assert.Equal(shortWindow.FindControl<TextBlock>("ReasonText")!.FindAncestorOfType<Border>()!.Bounds.Height, text.FindAncestorOfType<Border>()!.Bounds.Height);

        shortWindow.Close();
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
            Username = "dan@example.com",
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
