using Keypaste.Desktop.Tests.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Cards;

/// <summary>A prompt's time left is whole and named with the whole time from its first tick and drains to empty; a prompt is arming until it arms, and again once disarmed, only while its allow waits for nothing else.</summary>
[Trait("Level", "Integration")]
public sealed class PromptTimeAndArmingTests
{
    [Fact]
    public void The_time_left_starts_whole_named_with_the_whole_time_and_drains_to_empty()
    {
        using AgentCardSample on = new();
        var prompt = on.Card(on.Migrate());

        prompt.Tick(TimeSpan.FromSeconds(45));
        Assert.Equal((1d, "Joins the waiting list in 0:45"), (prompt.TimeLeft, prompt.DeniesIn));

        prompt.Tick(TimeSpan.FromSeconds(22.5));
        Assert.Equal((0.5, "Joins the waiting list in 0:23"), (prompt.TimeLeft, prompt.DeniesIn));

        prompt.Tick(TimeSpan.FromSeconds(-1));
        Assert.Equal((0d, "Joins the waiting list in 0:00"), (prompt.TimeLeft, prompt.DeniesIn));
    }

    [Fact]
    public void A_prompt_is_arming_until_it_arms_and_again_when_it_is_disarmed()
    {
        using AgentCardSample on = new();
        var prompt = on.Card(on.Migrate());

        Assert.True(prompt.IsArming);

        prompt.Arm();
        Assert.False(prompt.IsArming);

        prompt.Disarm();
        Assert.True(prompt.IsArming);
    }

    [Fact]
    public void A_picker_with_nothing_picked_is_not_arming_but_waiting_for_a_pick()
    {
        using AgentCardSample on = new();
        var picker = on.Card(on.Pick());

        Assert.False(picker.IsArming);

        picker.Picked = picker.Options[0];
        Assert.True(picker.IsArming);
    }
}
