using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>What a move or a folder's rename says of connected agents: each one that would see more of the items, or less, and how much.</summary>
[Trait("Level", "Unit")]
public sealed class SightNotesTests
{
    [Fact]
    public void Each_widening_and_narrowing_is_named_with_how_far_it_goes()
    {
        Assert.Null(SightNotes.Of([], several: true));
        Assert.Equal("cursor can then see them.", SightNotes.Of([new AgentSightChange("cursor", ExposureReach.None, ExposureReach.Entry)], several: true));
        Assert.Equal(
            "claude-code can then see only its project values. cursor can then no longer see it.",
            SightNotes.Of([new AgentSightChange("claude-code", ExposureReach.Entry, ExposureReach.ProjectFields), new AgentSightChange("cursor", ExposureReach.Entry, ExposureReach.None)], several: false));
        Assert.Equal(
            "claude-code can then see all of them, not only their project values.",
            SightNotes.Of([new AgentSightChange("claude-code", ExposureReach.ProjectFields, ExposureReach.Entry), new AgentSightChange("claude-code", ExposureReach.ProjectFields, ExposureReach.Entry)], several: true));
    }
}
