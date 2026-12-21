using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// An agent's value in the app's own window (DESIGN screen 6A): the question first, the value masked until Reveal, the origin and the
/// rotation on the warning line, Deny focused, Save only once armed, by a click or by Return on a focused Save, never by Return alone, and, where it replaces a value, only
/// once that replace, naming the field and when its value last changed, is confirmed.
/// </summary>
[Trait("Level", "UI")]
public sealed class SuppliedValuePromptTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal const string StripeKey = "rk_test_51Hq8xTQmFakeRestrictedKeyForTheSeedScript";

    internal static SuppliedValuePrompt Prompt(bool replaces = false) =>
        SuppliedValuePrompt.For(
            "claude-code",
            "claude-code",
            "STRIPE_KEY",
            "myapp",
            "dev",
            "I created a restricted test key in your Stripe dashboard for the seed script. Saving it so it isn't left in the chat.",
            StripeKey,
            [
                new SuppliedTarget(replaces ? "Personal/Dev/Stripe" : string.Empty, "Stripe", "Personal › Dev", Creates: !replaces, Replaces: replaces, Changed: replaces ? "item changed 3 Dec 2026" : string.Empty),
                new SuppliedTarget("Personal/Dev/Payments", "Payments", "Personal › Dev", Creates: false, Replaces: false),
            ]) with
        {
            Identity = new RequesterIdentity("claude-code", "Claude Code"),
        };

    [Fact]
    public Task It_asks_first_shows_the_value_masked_marks_where_it_came_from_and_Return_with_nothing_focused_saves_nothing() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskAsync(Prompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = Assert.IsType<SuppliedValueWindow>(shown[0]);
            var prompt = (SuppliedValueViewModel)window.DataContext!;

            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.Equal("STRIPE_KEY", Text(window, "TitleText"));
            Assert.Equal("Value from claude-code", Text(window, "ValueLabelText"));
            Assert.Equal("It will be marked \"supplied by claude-code; a model has seen it\". Rotate it at Stripe when you can. Save it only if you know where this key came from.", Text(window, "WarningText"));
            Assert.Equal("keypaste keeps it in Stripe for myapp · dev until you change it. Asked every time.", Text(window, "ConsequenceText"));
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text?.Contains(StripeKey, StringComparison.Ordinal) == true);
            var value = window.FindControl<RevealedValue>("RevealedText")!;
            var mark = Assert.IsType<TagChip>(value.FindAncestorOfType<TagChip>());
            Assert.Contains("outline", mark.Classes);
            Assert.True(mark.IsEffectivelyVisible);
            Assert.Equal(new string('•', RevealedValue.MaskDots), value.Rendered);
            Assert.Same(value, window.FindControl<RevealButton>("Reveal")!.Target);
            AutomationSurface.AssertNothingExposes(window, StripeKey);
            Assert.Equal("Save", window.FindControl<Button>("AllowOnce")!.Content);
            Assert.Null(window.FindControl<Button>("AlwaysAllow"));

            Key(window, PhysicalKey.Enter);
            Assert.False(prompt.IsAnswered, "Return answered before the card was armed");

            prompt.Arm();
            Key(window, PhysicalKey.Enter);
            Assert.False(prompt.IsAnswered, "Return with nothing focused saved a value an agent supplied");
            Click(window, "AllowOnce");

            Assert.Equal(new SuppliedAnswer(ApprovalAnswer.ApprovedOnce, 0, false), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Saving_over_a_value_waits_until_the_person_confirms_the_replace() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var asking = channel.AskAsync(Prompt(replaces: true), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = shown[0];
            var prompt = (SuppliedValueViewModel)window.DataContext!;
            prompt.Arm();

            Assert.True(window.FindControl<CheckBox>("ConfirmReplace")!.IsVisible);
            Assert.Equal("Replace STRIPE_KEY in Stripe, item changed 3 Dec 2026; the old value stays in its history.", prompt.ReplaceLine);
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text?.Contains(StripeKey, StringComparison.Ordinal) == true);
            Assert.False(window.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled);
            prompt.ConfirmsReplace = true;
            WindowInput.Drain();
            Click(window, "AllowOnce");

            Assert.Equal(new SuppliedAnswer(ApprovalAnswer.ApprovedOnce, 0, true), await asking.WaitAsync(_wait, Token));
        });

    [Fact]
    public Task Another_place_can_be_chosen_and_Deny_saves_nothing() =>
        HeadlessSession.On(async () =>
        {
            var (channel, shown) = Channel();

            var chosen = channel.AskAsync(Prompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var prompt = (SuppliedValueViewModel)shown[0].DataContext!;
            prompt.Chosen = prompt.Targets[1];
            WindowInput.Drain();
            Assert.Equal("It will be marked \"supplied by claude-code; a model has seen it\". Rotate it at Payments when you can. Save it only if you know where this key came from.", Text(shown[0], "WarningText"));
            Click(shown[0], "AllowOnce");
            Assert.Equal(new SuppliedAnswer(ApprovalAnswer.ApprovedOnce, 1, false), await chosen.WaitAsync(_wait, Token));

            var denied = channel.AskAsync(Prompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(_clock, () => shown.Count == 2 && IsInFront(shown[1]));
            Click(shown[1], "Deny");
            Assert.Equal(new SuppliedAnswer(ApprovalAnswer.Denied, null, false), await denied.WaitAsync(_wait, Token));
        });

    private readonly ManualClock _clock = new(AppClock.Start);

    private (WindowApprovalChannel Channel, List<Window> Shown) Channel()
    {
        var channel = new WindowApprovalChannel(_clock, ApprovalLimits.Default.Window);
        List<Window> shown = [];
        channel.Shown += (_, window) => shown.Add(window);
        return (channel, shown);
    }
}
