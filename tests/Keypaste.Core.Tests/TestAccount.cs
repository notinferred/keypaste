using Keypaste.Core.Account;
using Keypaste.Core.Audit;
using Keypaste.Core.Settings;
using Keypaste.Core.Terms;

namespace Keypaste.Core.Tests;

/// <summary>A keypaste account a test signs its home in to, so links on the default endpoint can be made.</summary>
internal static class TestAccount
{
    internal const string Token = "kpa_AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA";

    internal const string Id = "c8790893-32a2-41b2-baf5-a860c1bb22a7";

    internal const string Email = "sam@acme.dev";

    internal static readonly DateTimeOffset IssuedAt = new(2026, 9, 1, 9, 30, 0, TimeSpan.Zero);

    /// <summary>Signs <paramref name="home"/> in, as <c>keypaste account login</c> would have.</summary>
    internal static SignedInAccount SignIn(string home)
    {
        var account = new SignedInAccount(Id, Email, Token, IssuedAt);
        new AccountStore(home).Save(account);
        return account;
    }

    /// <summary>Records <paramref name="home"/>'s agreement to the terms of use, as the app or <c>keypaste account login</c> asks for once.</summary>
    internal static void AgreeToTerms(string home)
    {
        var path = KeypasteHome.SettingsPath(home);
        Directory.CreateDirectory(home);
        AppSettings.Save(path, TermsOfUse.Carried.AgreedIn(AppSettings.Load(path)));
    }
}
