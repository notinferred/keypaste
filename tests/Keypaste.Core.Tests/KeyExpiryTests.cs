using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A card says when a key expires only once that is near or past, in the person's own days.</summary>
[Trait("Level", "Unit")]
public sealed class KeyExpiryTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 25, 9, 0, 0, TimeSpan.FromHours(-6));

    [Theory]
    [InlineData("2026-12-30T12:00:00-06:00", "DATABASE_URL expires in 5 days, 30 December", false)]
    [InlineData("2027-01-02T12:00:00-06:00", "DATABASE_URL expires in 8 days, 2 January 2027", false)]
    [InlineData("2026-12-26T05:30:00+00:00", "DATABASE_URL expires today, 25 December", false)]
    [InlineData("2026-12-26T12:00:00-06:00", "DATABASE_URL expires tomorrow, 26 December", false)]
    [InlineData("2026-12-25T08:00:00-06:00", "DATABASE_URL expired today, 25 December", true)]
    [InlineData("2026-12-24T23:00:00-06:00", "DATABASE_URL expired yesterday, 24 December", true)]
    [InlineData("2026-12-22T12:00:00-06:00", "DATABASE_URL expired 3 days ago, 22 December", true)]
    public void AKeyNearItsDate_SaysWhen(string expires, string said, bool hasExpired)
    {
        var expiry = KeyExpiry.Of(Ask(Key("DATABASE_URL", expires)), _now)!;

        Assert.Equal(said, Word.Join(expiry.Words));
        Assert.Equal(hasExpired, expiry.HasExpired);
        Assert.Equal("DATABASE_URL", Assert.Single(expiry.Words, word => word.IsName).Text);
    }

    [Fact]
    public void AKeyWithNoDateOrAFarOne_SaysNothing()
    {
        Assert.Null(KeyExpiry.Of(Ask(Key("DATABASE_URL", null)), _now));
        Assert.Null(KeyExpiry.Of(Ask(Key("DATABASE_URL", "2027-01-09T12:00:00-06:00")), _now));
    }

    [Fact]
    public void TheDaysAreTheOnesSettingsRemindsBy()
    {
        var soon = Ask(Key("DATABASE_URL", "2026-12-30T12:00:00-06:00"));
        var past = Ask(Key("DATABASE_URL", "2026-12-22T12:00:00-06:00"));

        Assert.Null(KeyExpiry.Of(soon with { ExpiryReminderDays = 0 }, _now));
        Assert.Null(KeyExpiry.Of(soon with { ExpiryReminderDays = 3 }, _now));
        Assert.True(KeyExpiry.Of(past with { ExpiryReminderDays = 0 }, _now)!.HasExpired);
    }

    [Theory]
    [InlineData("2026-12-22T12:00:00-06:00", "2026-12-23T12:00:00-06:00", "A_KEY and B_KEY have expired", true)]
    [InlineData("2026-12-22T12:00:00-06:00", "2026-12-28T12:00:00-06:00", "A_KEY and B_KEY have expired or expire soon", true)]
    [InlineData("2026-12-27T12:00:00-06:00", "2026-12-28T12:00:00-06:00", "A_KEY and B_KEY expire soon", false)]
    public void SeveralKeysNearTheirDates_AreNamedInOneLine(string first, string second, string said, bool hasExpired)
    {
        var expiry = KeyExpiry.Of(Ask(Key("B_KEY", second), Key("A_KEY", first), Key("FAR_KEY", null)), _now)!;

        Assert.Equal(said, Word.Join(expiry.Words));
        Assert.Equal(hasExpired, expiry.HasExpired);
    }

    private static AskedKey Key(string name, string? expires) =>
        new(name, name, "00", "password", new RuledType(FieldType.Secret))
        {
            IsOnlySecret = true,
            Expires = expires is null ? null : DateTimeOffset.Parse(expires, System.Globalization.CultureInfo.InvariantCulture),
        };

    private static AgentAsk Ask(params AskedKey[] keys) => new(Who.Agent("Claude Code"), "Claude Code", AskedFor.Command, keys) { What = "npm run seed" };
}
