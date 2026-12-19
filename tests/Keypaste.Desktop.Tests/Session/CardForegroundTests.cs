using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// An agent's card answers an allow only once it has been in front for 0.3 seconds, counted from its activation: on Windows a screen
/// reader's invoke moves the focus to Allow once, which activates the card just before the invoke runs, and that invoke once released a value.
/// </summary>
[Trait("Level", "UI")]
public sealed class CardForegroundTests
{
    private static ApprovalPrompt Secret() =>
        ApprovalPrompt.For("claude-code", new EntryName("acts", "acts-field"), "ACTS_TOKEN", "R.1a: a request a person allows once", "claude-code");

    private static void Invoke(Button button) =>
        ControlAutomationPeer.CreatePeerForElement(button).GetProvider<IInvokeProvider>()!.Invoke();

    [Fact]
    public Task An_invoke_that_activates_the_card_as_it_runs_releases_nothing_and_one_after_its_time_in_front_answers() => HeadlessSession.On(() =>
    {
        var prompt = new ApprovalViewModel(Secret());
        var clock = new ManualClock(AppClock.Start);
        var card = new ApprovalWindow(prompt) { Clock = clock };
        card.Show();
        WindowInput.Drain();
        clock.Advance(TimeSpan.FromSeconds(5));
        WindowInput.Deactivate(card);
        var allow = card.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "AllowOnce");

        // As Windows does for an automation invoke: the card is activated, its Allow once focused, and the invoke runs at once.
        card.Activate();
        WindowInput.Drain();
        Assert.True(card.IsActive, "the headless card did not take the activation, so the test shows nothing");
        Invoke(allow);
        WindowInput.Drain();
        Assert.False(prompt.Answer.IsCompleted, "an invoke answered the card the instant it was activated");

        clock.Advance(PromptWindow.FrontDelay);
        Invoke(allow);
        WindowInput.Drain();
        Assert.True(prompt.Answer.IsCompleted, "Allow once after the card's time in front answered nothing");
        Assert.Equal(ApprovalAnswer.ApprovedOnce, prompt.Answer.Result);
        card.Close();
    });
}
