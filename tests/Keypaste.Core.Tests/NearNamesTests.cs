using Xunit;

namespace Keypaste.Core.Tests;

[Trait("Level", "Unit")]
public sealed class NearNamesTests
{
    private static readonly string[] _names = ["DATABASE_URL", "STRIPE_KEY", "STRIPE_SECRET_KEY", "PORT", "HOST"];

    [Theory]
    [InlineData("database_url", "DATABASE_URL")]
    [InlineData("DATABSE_URL", "DATABASE_URL")]
    [InlineData("DATABASE_ULR", "DATABASE_URL")]
    [InlineData("STRIPE_KEYS", "STRIPE_KEY")]
    [InlineData("PROT", "PORT")]
    public void A_name_with_a_slip_or_two_finds_the_one_that_was_meant(string typed, string meant) =>
        Assert.Equal([meant], NearNames.Of(typed, _names));

    /// <summary>Two slips in a short name make another name, so nobody is pointed at a key they didn't mean.</summary>
    [Fact]
    public void A_short_name_two_slips_away_is_another_name() => Assert.Empty(NearNames.Of("MOST", ["PORT"]));

    [Fact]
    public void A_name_of_its_own_is_near_nothing() => Assert.Empty(NearNames.Of("SENTRY_DSN", _names));

    [Fact]
    public void The_closest_come_first_and_never_more_than_three() =>
        Assert.Equal(["API_KEY", "API_KEY_1", "API_KEY_2"], NearNames.Of("api_key", ["API_KEY_3", "API_KEY_2", "API_KEY_1", "API_KEY"]));
}
