using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>Windows Hello or Touch ID as a person who turned it on earlier left it, since it is off for every vault until then.</summary>
internal static class QuickUnlockAnswers
{
    /// <summary>Has the settings this session reads say it is on for <paramref name="vault"/>, asking nothing and keeping no copy yet.</summary>
    internal static void TurnedOnEarlier(this AppVaultSession session, string vault)
    {
        var path = KeypasteHome.SettingsPath(session.Home);
        var asked = VaultIdentity.Of(session.Home, vault);
        using var turn = AppSettings.Writing.EnterScope();
        var settings = AppSettings.Load(path);

        // Tests that launch the app share one home, so the answers finished tests left there go.
        var recent = settings with { QuickUnlock = [.. settings.QuickUnlock.TakeLast(20)] };
        Assert.True(AppSettings.Save(path, recent.WithQuickUnlock(asked, on: true)), $"{path} couldn't be saved");
    }
}
