using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>A cell says and offers what a problem's kind means, whatever sentence Core gives it.</summary>
[Trait("Level", "Unit")]
public sealed class EnvProfileCellTests
{
    [Theory]
    [InlineData(EnvProblemKind.Expired, "expired", "Expired")]
    [InlineData(EnvProblemKind.Placeholder, "placeholder", "Said some other way")]
    [InlineData(EnvProblemKind.OnSeveralItems, "on two items", "")]
    [InlineData(EnvProblemKind.Reference, "said some other way", "Said some other way")]
    public void The_kind_decides_the_words(EnvProblemKind kind, string inAList, string inTheRow)
    {
        var problem = new EnvProblem("KEY", "said some other way") { Kind = kind };

        Assert.Equal(inAList, EnvProfileCell.Shorten(problem));
        Assert.Equal(inTheRow, Cell(problem).Note);
    }

    /// <summary>A run asks which item to use, so only what it would refuse anyway stops it.</summary>
    [Fact]
    public void A_pick_a_run_asks_for_is_no_refusal()
    {
        var pick = new EnvProblem("KEY", "a") { Kind = EnvProblemKind.OnSeveralItems };

        Assert.Null(Cell(pick).Refusal);
        Assert.Equal(EnvProblemKind.Expired, Cell(pick, new EnvProblem("KEY", "b") { Kind = EnvProblemKind.Expired }).Refusal?.Kind);
    }

    [Theory]
    [InlineData("expired, as this sentence starts")]
    [InlineData("holds the KeePass placeholder, as this one does")]
    [InlineData("is on more than one item, as this one does")]
    public void A_sentence_alone_decides_nothing(string reason)
    {
        var cell = Cell(new EnvProblem("KEY", reason));

        Assert.Equal(reason[1..], cell.Note[1..]);
        Assert.False(cell.Clashes);
    }

    [Fact]
    public void Several_items_nobody_picked_between_offer_the_pick_by_their_kind()
    {
        Assert.True(Cell(new EnvProblem("KEY", "said some other way") { Kind = EnvProblemKind.OnSeveralItems }).Clashes);

        // An expired item is the first thing to settle, as before.
        Assert.False(Cell(new EnvProblem("KEY", "a") { Kind = EnvProblemKind.Expired }, new EnvProblem("KEY", "b") { Kind = EnvProblemKind.OnSeveralItems }).Clashes);
    }

    private static EnvProfileCell Cell(params EnvProblem[] problems) => new("dev", EnvCellState.Unusable, problems, null, new RelayCommand(() => { }))
    {
        Holders = [new EnvPickChoice("one", string.Empty, false, new AsyncRelayCommand(() => Task.CompletedTask)), new EnvPickChoice("two", string.Empty, false, new AsyncRelayCommand(() => Task.CompletedTask))],
    };
}
