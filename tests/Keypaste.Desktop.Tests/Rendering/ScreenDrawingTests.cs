using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The demo vault the screens draw is the same on every build, so an export redraws only screens that changed.</summary>
[Trait("Level", "Integration")]
public sealed class ScreenDrawingTests
{
    private const string _master = "correct horse battery staple";

    [Fact]
    public void Building_the_demo_vault_twice_gives_the_same_ids_and_times()
    {
        var first = Items();
        var second = Items();

        Assert.NotEmpty(first);
        Assert.All(first, item => Assert.NotNull(item.Id));
        Assert.Equal(first, second);
        Assert.All(first, item => Assert.Equal(ScreenDrawing.DemoVault.WrittenAt, item.Modified.UtcDateTime));
    }

    private static List<(string Path, string? Id, DateTimeOffset Created, DateTimeOffset Modified, string Revisions)> Items()
    {
        using var demo = new ScreenDrawing.DemoVault();
        using var vault = ClaimedVault.Open(demo.Path, _master);

        return
        [
            .. vault.ReadEntries().Select(entry =>
            {
                var name = EntryName.Of(entry);
                var times = vault.ReadTimes(name)!;
                var revisions = string.Join(",", vault.ReadHistory(name)!.Select(revision => revision.ModifiedUtc.ToString("O")));
                return ($"{entry.GroupPath}/{entry.Title}", entry.Uuid, times.Created, times.Modified, revisions);
            }),
        ];
    }
}
