using Keypaste.Core.Home;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which changes of old .env items were dismissed on this computer, kept by their records' IDs alone.</summary>
[Trait("Level", "Integration")]
public sealed class DismissedEnvChangesTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-dismissed-").FullName;

    private string File_ => KeypasteHome.DismissedEnvChangesPath(_home);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void A_dismissed_change_is_told_no_more_and_the_file_holds_its_records_alone()
    {
        var first = Change("API_KEY", "aa11");
        var second = Change("OTHER", "bb22");

        Assert.Equal([first, second], DismissedEnvChanges.Without([first, second], _home));
        Assert.True(DismissedEnvChanges.Dismiss(first.Records, _home));
        Assert.Equal([second], DismissedEnvChanges.Without([first, second], _home));
        Assert.True(DismissedEnvChanges.Dismiss(second.Records, _home));

        Assert.Empty(DismissedEnvChanges.Without([first, second], _home));
        Assert.Equal(["aa11", "bb22"], File.ReadAllLines(File_).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_dismissed_change_another_copy_recorded_too_stays_dismissed()
    {
        Assert.True(DismissedEnvChanges.Dismiss(["aa11"], _home));

        Assert.Empty(DismissedEnvChanges.Without([Change("API_KEY", "aa11", "cc33")], _home));
    }

    [Fact]
    public void A_file_that_cannot_be_read_dismisses_nothing_and_is_not_replaced()
    {
        Assert.True(DismissedEnvChanges.Dismiss(["aa11"], _home));
        var change = Change("API_KEY", "aa11");

        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal([change], DismissedEnvChanges.Without([change], _home));
            Assert.False(DismissedEnvChanges.Dismiss(["bb22"], _home));
        }

        Assert.Equal(["aa11"], File.ReadAllLines(File_));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void A_file_over_the_limit_dismisses_nothing_until_a_dismissal_replaces_it(int over, bool dismissed)
    {
        const string Id = "aa11\n";
        File.WriteAllText(File_, Id + new string('\n', DismissedEnvChanges.MaximumBytes - Id.Length + over));
        var change = Change("API_KEY", "aa11");

        Assert.Equal(dismissed ? 0 : 1, DismissedEnvChanges.Without([change], _home).Count);
        Assert.True(DismissedEnvChanges.Dismiss(change.Records, _home));
        Assert.Empty(DismissedEnvChanges.Without([change], _home));
        Assert.Equal(["aa11"], File.ReadAllLines(File_));
    }

    private static EnvDifference Change(string key, params string[] records) =>
        new("shop", ["dev"], key, EnvDifferenceKind.Changed) { Value = "made-up-in-use", EnvValue = "made-up-other", Records = records };
}
