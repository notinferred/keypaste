using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Controls.ButtonStatesTests;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Views.Cards;

/// <summary>Each card's answers keep their targets and take pointer and keyboard input only when permitted.</summary>
[Trait("Level", "UI")]
public sealed class CardAnswerButtonTests
{
    private static ApprovalWindow Approval() => new(new ApprovalViewModel(
        ApprovalPrompt.For("Claude Code", new EntryName("work", "github"), "password", "deploy", "claude-code") with { OffersAlways = true }));

    [Theory]
    [InlineData("Deny", "Deny", "KpDanger", ApprovalAnswer.Denied)]
    [InlineData("AllowOnce", "Allow once", "KpOnAccent", ApprovalAnswer.ApprovedOnce)]
    [InlineData("AlwaysAllow", "Always allow", "KpText2", ApprovalAnswer.AlwaysAllowed)]
    public Task Each_answer_changes_under_the_pointer_and_gives_its_own_answer_on_release(string name, string words, string ink, ApprovalAnswer expected) =>
        HeadlessSession.On(() =>
        {
            var card = Approval();
            Show(card, clock =>
            {
                var button = card.FindControl<Button>(name)!;
                var primary = expected == ApprovalAnswer.ApprovedOnce;
                var peer = ControlAutomationPeer.CreatePeerForElement(button);
                Assert.Equal(words, peer.GetName());
                Assert.Equal(name, peer.GetAutomationId());
                Assert.Equal(primary ? FontWeight.Medium : FontWeight.Normal, Face(button).FontWeight);
                AssertHover(card, button, primary ? "AccentButtonBackground" : "KpFillControl", primary ? "AccentButtonBackgroundPointerOver" : "ButtonBackgroundPointerOver", ink);
                AssertNothingFocused(card, "hover took focus");
                Assert.False(IsAnswered(card));

                clock.Advance(PromptWindow.FrontDelay);
                WindowInput.Press(card, button);
                AssertFace(Face(button), primary ? "AccentButtonBackgroundPressed" : "ButtonBackgroundPressed", ink);
                Assert.False(IsAnswered(card));
                WindowInput.Release(card, button);
                AssertAnswer(card, expected);
            });
        });

    [Fact]
    public Task The_first_answer_keeps_its_refusal_colour_and_spoken_label_across_cards() => HeadlessSession.On(() =>
    {
        foreach (var (_, window) in CardFrameTests.EveryCard())
        {
            using var lifetime = window.DataContext as IDisposable;
            var card = Assert.IsAssignableFrom<PromptWindow>(window);
            Show(card, _ =>
            {
                var deny = card.FindControl<Button>("Deny")!;
                Assert.Same(deny, Assert.IsAssignableFrom<Panel>(deny.Parent).Children[0]);
                Assert.Equal(deny.Content, ControlAutomationPeer.CreatePeerForElement(deny).GetName());
                AssertHover(card, deny, "KpFillControl", "ButtonBackgroundPointerOver", "KpDanger");
            });
        }
    });

    [Fact]
    public Task Delete_for_good_is_tinted_and_still_waits_for_the_card_to_be_in_front() => HeadlessSession.On(() =>
    {
        var card = new TerminalEditWindow(new TerminalEditViewModel(new TerminalEditPrompt
        {
            Command = "keypaste rm",
            Item = "work/github",
            Changes = ["Removes work/github for good."],
            DeletesForGood = true,
        }));
        Show(card, clock =>
        {
            var allow = card.FindControl<Button>("Allow")!;
            Assert.Equal("Delete for good", ControlAutomationPeer.CreatePeerForElement(allow).GetName());
            AssertHover(card, allow, "KpDangerTint", "KpDangerTintHover", "KpDanger");
            WindowInput.Tap(card, allow);
            Assert.False(IsAnswered(card));
            clock.Advance(PromptWindow.FrontDelay);
            WindowInput.Press(card, allow);
            AssertFace(Face(allow), "KpDangerTintPressed", "KpDanger");
            WindowInput.Release(card, allow);
            AssertAnswer(card, ApprovalAnswer.ApprovedOnce);
        });
    });

    [Fact]
    public Task Tab_draws_a_ring_on_the_answer_and_coming_back_clears_it() => HeadlessSession.On(() =>
    {
        var card = Approval();
        Show(card, _ =>
        {
            AssertNothingFocused(card, "the card opened with an answer focused");
            var deny = card.FindControl<Button>("Deny")!;
            Tap(card, PhysicalKey.Tab);
            Assert.True(deny.IsFocused);
            var layer = AdornerLayer.GetAdornerLayer(deny)!;
            var ring = Assert.IsType<Border>(Assert.Single(layer.Children));
            Assert.False(AdornerLayer.GetIsClipEnabled(ring));
            Assert.Equal(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, "KpFocus"), ring.BoxShadow);
            WindowInput.Deactivate(card);
            card.Activate();
            WindowInput.Drain();
            AssertNothingFocused(card, "coming back restored an answer's focus");
            Assert.DoesNotContain(ring, layer.Children);
            Assert.False(IsAnswered(card));
        });
    });

    [Fact]
    public Task A_value_enables_the_answers_in_place_and_never_reaches_automation() => HeadlessSession.On(() =>
    {
        using var prompt = new ValuePromptViewModel(ValuePromptTests.SuggestingPrompt(), NoClipboard.Instance, new ManualClock(AppClock.Start));
        var card = new ValuePromptWindow(prompt);
        Show(card, _ =>
        {
            var choice = Buttons(card).Where(button => Equals(button.Content, "Use this")).ToList();
            Assert.Equal(2, choice.Count);
            Assert.All(choice, button => AssertHover(card, button, "KpFillControl", "ButtonBackgroundPointerOver", "KpText2"));
            var once = card.FindControl<Button>("AllowOnce")!;
            var save = card.FindControl<Button>("SaveStep")!;
            var targets = (once.Bounds, save.Bounds);
            foreach (var button in new[] { once, save })
            {
                Assert.False(button.IsEffectivelyEnabled);
                Assert.False(button.Focus(NavigationMethod.Tab));
                WindowInput.Hover(card, button);
                AssertFace(Face(button), null, "KpDim");
                Assert.Equal(1, Face(button).BoxShadow.Count);
                WindowInput.Tap(card, button);
                Assert.False(prompt.IsAnswered);
                Assert.True(prompt.OnValueStep);
            }

            const string typed = "card-test-only-493";
            WindowInput.Click(card, card.FindControl<Control>("ValueInput")!);
            WindowInput.Type(card, typed);
            Assert.Equal(typed.Length, prompt.Value.MaskedLength);
            Assert.Equal(targets, (once.Bounds, save.Bounds));
            AssertHover(card, save, "KpFillControl", "ButtonBackgroundPointerOver", "KpText2");
            WindowInput.Hover(card, once);
            AssertFace(Face(once), "AccentButtonBackgroundPointerOver", "KpOnAccent");
            AutomationSurface.AssertNothingExposes(card, typed);
            Assert.False(prompt.IsAnswered);
            var deny = card.FindControl<Button>("Deny")!;
            AssertHover(card, deny, "KpFillControl", "ButtonBackgroundPointerOver", "KpDanger");
            WindowInput.Tap(card, deny);
            AssertAnswer(card, ApprovalAnswer.Denied);
        });
    });

    internal static void AssertHover(Window card, Button button, string rest, string hover, string ink)
    {
        Assert.True(button.IsEffectivelyEnabled);
        Assert.Equal(32, button.Bounds.Height);
        Assert.Equal(new Thickness(12, 0), button.Padding);
        var face = Face(button);
        Assert.Equal(new CornerRadius(7), face.CornerRadius);
        Assert.Equal(12.5, face.FontSize);
        AssertFace(face, rest, ink);
        var fill = Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color;
        WindowInput.Hover(card, button);
        Assert.True(button.IsPointerOver);
        Assert.NotEqual(fill, Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color);
        AssertFace(face, hover, ink);
        WindowInput.Leave(card);
        Assert.False(button.IsPointerOver);
        AssertFace(face, rest, ink);
    }

    private static void AssertAnswer(PromptWindow card, ApprovalAnswer expected)
    {
        var model = (PromptViewModel)card.DataContext!;
        Assert.True(model.IsAnswered);
        Assert.Equal(expected, model.Answer.Result);
    }

    private static void Show(PromptWindow card, Action<ManualClock> check)
    {
        var clock = new ManualClock(AppClock.Start);
        card.Clock = clock;
        try
        {
            card.Show();
            card.Activate();
            WindowInput.Drain();
            Assert.True(card.IsActive);
            check(clock);
        }
        finally
        {
            card.Close();
        }
    }
}
