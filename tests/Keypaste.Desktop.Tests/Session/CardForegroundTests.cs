using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// An agent's card releases nothing unless it is the window the system has in front when its allow is invoked, whatever the
/// window's own activation says: on Windows a screen reader's invoke once released a value while keypaste's main window had the foreground.
/// </summary>
[Trait("Level", "UI")]
public sealed class CardForegroundTests
{
    private static ApprovalPrompt Secret() =>
        ApprovalPrompt.For("claude-code", new EntryName("acts", "acts-field"), "ACTS_TOKEN", "R.1a: a request a person allows once", "claude-code");

    private static void Invoke(Button button) =>
        ControlAutomationPeer.CreatePeerForElement(button).GetProvider<IInvokeProvider>()!.Invoke();

    [Fact]
    public Task An_invoke_on_Allow_once_while_another_window_has_the_foreground_releases_nothing_and_the_next_in_front_answers() => HeadlessSession.On(() =>
    {
        var prompt = new ApprovalViewModel(Secret());
        var card = new ApprovalWindow(prompt);
        var systemFront = false;
        card.IsForegroundNow = () => systemFront;
        card.Show();
        card.Activate();
        WindowInput.Drain();
        Assert.True(card.IsActive, "the headless card did not count itself active, so the test shows nothing");
        var allow = card.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "AllowOnce");

        Invoke(allow);
        WindowInput.Drain();
        Assert.False(prompt.Answer.IsCompleted, "Allow once answered while another window had the system's foreground");

        systemFront = true;
        Invoke(allow);
        WindowInput.Drain();
        Assert.True(prompt.Answer.IsCompleted, "Allow once in front answered nothing");
        Assert.Equal(ApprovalAnswer.ApprovedOnce, prompt.Answer.Result);
        card.Close();
    });
}
