using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Desktop.ViewModels.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Cards;

/// <summary>A prompt's time left is whole and named with the whole time from its first tick and drains to empty; a prompt is arming until it arms, and again once disarmed, only while its allow waits for nothing else.</summary>
[Trait("Level", "Unit")]
public sealed class PromptTimeAndArmingTests
{
    private static ApprovalPrompt Request() =>
        ApprovalPrompt.For("claude-code", new EntryName("services", "Mail"), "password", "send the report", "mail-bot");

    [Fact]
    public void The_time_left_starts_whole_named_with_the_whole_time_and_drains_to_empty()
    {
        var prompt = new ApprovalViewModel(Request());

        prompt.Tick(TimeSpan.FromSeconds(45));
        Assert.Equal((1d, "Denies in 0:45"), (prompt.TimeLeft, prompt.DeniesIn));

        prompt.Tick(TimeSpan.FromSeconds(22.5));
        Assert.Equal((0.5, "Denies in 0:23"), (prompt.TimeLeft, prompt.DeniesIn));

        prompt.Tick(TimeSpan.FromSeconds(-1));
        Assert.Equal((0d, "Denies in 0:00"), (prompt.TimeLeft, prompt.DeniesIn));
    }

    [Fact]
    public void A_prompt_is_arming_until_it_arms_and_again_when_it_is_disarmed()
    {
        var prompt = new ApprovalViewModel(Request());

        Assert.True(prompt.IsArming);

        prompt.Arm();
        Assert.False(prompt.IsArming);

        prompt.Disarm();
        Assert.True(prompt.IsArming);
    }

    [Fact]
    public void A_picker_with_nothing_picked_is_not_arming_but_waiting_for_a_pick()
    {
        var name = new EntryName("services", "Mail");
        ItemCandidate Candidate(string item) => new() { Name = name, Item = item, Title = "Mail", Group = "services", Username = item, Url = string.Empty };
        var picker = new ItemPickViewModel(Request() with { Candidates = [Candidate("A"), Candidate("B")] });

        Assert.False(picker.IsArming);

        picker.Picked = picker.Rows[0];
        Assert.True(picker.IsArming);
    }
}
