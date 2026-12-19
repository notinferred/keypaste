using Avalonia.Controls;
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
}
