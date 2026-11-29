using Keypaste.Core.Account;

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
}
