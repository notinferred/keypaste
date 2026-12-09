using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Where several prompts wait their turn, each says which it is, "1 of N", and the next opens where the last was (DESIGN Interaction 8,
/// S-0008a); each is still answered on its own, with its own 45 seconds (THREATS.md T-11).
/// </summary>
[Trait("Level", "UI")]
public sealed class PromptQueueTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task A_prompt_with_others_behind_says_1_of_N_and_the_next_opens_where_it_was() =>
        HeadlessSession.On(async () =>
        {
            var clock = new ManualClock(AppClock.Start);
            var turns = new PromptTurns();
            var channel = new WindowApprovalChannel(clock, ApprovalLimits.Default.Window, screen: new WindowApprovalChannel.Screen { Turns = turns });
            var shown = new List<Window>();
            channel.Shown += (_, window) => shown.Add(window);
            using var gate = new ApprovalGate(channel, clock, ApprovalLimits.Default, turns);

            var first = gate.AskAsync("FIRST|password", Prompt("FIRST"), Token, "agent\0claude-code").AsTask();
            await Until(() => shown.Count == 1);
            var head = (PromptViewModel)shown[0].DataContext!;
            Assert.False(head.HasPlace, "a prompt alone said which it was");

            var second = gate.AskAsync("SECOND|password", Prompt("SECOND"), Token, "agent\0claude-code").AsTask();
            var third = gate.AskAsync("THIRD|password", Prompt("THIRD"), Token, "agent\0claude-code").AsTask();
            await Until(() => head.Place == "1 of 3");
            Assert.Equal("1 of 3", Text(shown[0]));

            var moved = new PixelPoint(37, 61);
            shown[0].Position = moved;
            head.Escape();
            Assert.Equal(ApprovalAnswer.Denied, await first.WaitAsync(_wait, Token));
            await Until(() => shown.Count == 2);

            Assert.Equal(moved, shown[1].Position);
            Assert.Equal("1 of 2", ((PromptViewModel)shown[1].DataContext!).Place);
            ((PromptViewModel)shown[1].DataContext!).Escape();
            Assert.Equal(ApprovalAnswer.Denied, await second.WaitAsync(_wait, Token));
            await Until(() => shown.Count == 3);
            Assert.False(((PromptViewModel)shown[2].DataContext!).HasPlace, "the last prompt said others waited");
            ((PromptViewModel)shown[2].DataContext!).Escape();
            Assert.Equal(ApprovalAnswer.Denied, await third.WaitAsync(_wait, Token));
        });

    private static ApprovalPrompt Prompt(string entry) => ApprovalPrompt.For("claude-code", new EntryName("env/dev", entry), "password", "deploy");

    // What the head's place says, as drawn.
    private static string? Text(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Name == "Place")?.Text;

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + _wait;

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the prompts never reached that state");
            WindowInput.Drain();
            await Task.Delay(20, Token);
        }
    }
}
