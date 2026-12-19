using Avalonia.Controls;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// An agent's request to save a value in the app's own prompt window: focus on Cancel, no value entered for the
/// person, Save pressable as soon as a value is entered, and the value handed back only on Save.
/// </summary>
[Trait("Level", "UI")]
public sealed class SaveValueWindowTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static SavePrompt Prompt() => SavePrompt.For("Claude Code", "claude-code", "work/stripe", "STRIPE_KEY", "the new key") with { Creates = true };

    [Fact]
    public Task Save_hands_back_the_value_entered_and_Cancel_hands_back_none() =>
        HeadlessSession.On(async () =>
        {
            var clock = new ManualClock(AppClock.Start);
            var channel = new WindowApprovalChannel(clock, ApprovalLimits.Default.Window);
            List<Window> shown = [];
            channel.Shown += (_, window) => shown.Add(window);

            var saving = channel.AskToSaveAsync(Prompt(), Token).AsTask();
            await PromptedApp.InFrontAsync(clock, () => shown.Count == 1 && IsInFront(shown[0]));
            var window = Assert.IsType<SaveValueWindow>(shown[0]);
            DrawnFrame.Capture(window);
            var prompt = (SaveValueViewModel)window.DataContext!;

            AssertNothingFocused(window, "the prompt opened with a control focused");
            Assert.Equal("Creates the item work/stripe and saves STRIPE_KEY there.", Text(window, "PlacementText"));
            Assert.False(window.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled);

            foreach (var key in "sk_live_new")
            {
                prompt.Value.Type(key);
            }

            WindowInput.Drain();
            Assert.True(window.FindControl<Button>("AllowOnce")!.IsEffectivelyEnabled);
            Click(window, "AllowOnce");

            Assert.Equal(new SaveAnswer(ApprovalAnswer.ApprovedOnce, "sk_live_new"), await saving.WaitAsync(_wait, Token));

            var cancelling = channel.AskToSaveAsync(Prompt(), Token).AsTask();
            await PromptedApp.UntilAsync(() => shown.Count == 2);
            ((SaveValueViewModel)shown[1].DataContext!).Value.Type('x');
            Click(shown[1], "Deny");

            Assert.Equal(new SaveAnswer(ApprovalAnswer.Denied, null), await cancelling.WaitAsync(_wait, Token));
        });
}
