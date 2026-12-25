using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Desktop.Tests;

[Trait("Level", "UI")]
public sealed class IsolatedHomeTests
{
    /// <summary>Every app a test launches reads one home, so what one test's app left there must not decide how the next one's starts.</summary>
    [Theory]
    [InlineData(KeypasteHome.UninstalledFileName)]
    [InlineData(KeypasteHome.RecentFileName)]
    [InlineData(KeypasteHome.SettingsFileName)]
    public async Task A_test_starts_without_what_an_earlier_one_left(string file)
    {
        var home = KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
        // A home somebody named holds their own files, so nothing is written there.
        Assert.StartsWith("keypaste-desktop-tests-home-", Path.GetFileName(home), StringComparison.Ordinal);
        var path = Path.Combine(home, file);

        await HeadlessSession.On(() => File.WriteAllText(path, string.Empty));

        await HeadlessSession.On(() => Assert.False(File.Exists(path), $"{file} was still there"));
    }
}
