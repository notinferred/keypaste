using Keypaste.Core.Audit;
using Keypaste.Core.Settings;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Whether the upgrade's notice was shown is this computer's, in <c>app.toml</c>, and the app's own saves keep it.</summary>
[Trait("Level", "Integration")]
public sealed class HomeLastsNoticeTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-lasts-notice-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void A_home_with_no_settings_is_not_told_and_once_told_stays_told_through_the_apps_save()
    {
        var notice = new HomeLastsNotice(_home);
        var before = notice.Shown;

        notice.MarkShown();
        var path = KeypasteHome.SettingsPath(_home);
        Assert.True(AppSettings.TryLoad(path, out var settings));
        Assert.True(AppSettings.Save(path, settings with { IdleTimeoutSeconds = 600 }));

        Assert.False(before);
        Assert.True(new HomeLastsNotice(_home).Shown);
        Assert.Equal(600, AppSettings.Load(path).IdleTimeoutSeconds);
    }
}
