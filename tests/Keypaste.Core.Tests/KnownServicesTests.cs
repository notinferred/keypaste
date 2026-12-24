using Keypaste.Core.Recommendations;
using Keypaste.Core.Web;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a website or a variable's exact name says of the service behind it, and which names keypaste may make a value for.</summary>
[Trait("Level", "Unit")]
public sealed class KnownServicesTests
{
    [Theory]
    [InlineData("STRIPE_SECRET_KEY", VariableOrigin.Issued)]
    [InlineData("AWS_SECRET_ACCESS_KEY", VariableOrigin.Issued)]
    [InlineData("SESSION_SECRET", VariableOrigin.Generated)]
    [InlineData("JWT_SECRET", VariableOrigin.Generated)]
    [InlineData("ACME_API_KEY", VariableOrigin.Unknown)]
    [InlineData("STRIPE_SESSION_SECRET", VariableOrigin.Unknown)]
    [InlineData("MY_JWT_SECRET", VariableOrigin.Unknown)]
    [InlineData("session_secret", VariableOrigin.Unknown)]
    [InlineData(" SESSION_SECRET", VariableOrigin.Unknown)]
    [InlineData("SESSION_SECRET\n", VariableOrigin.Unknown)]
    [InlineData("SESSION_SECRET\",\"origin\":\"generated", VariableOrigin.Unknown)]
    [InlineData("SECRET", VariableOrigin.Unknown)]
    [InlineData("", VariableOrigin.Unknown)]
    public void Only_a_name_known_whole_is_said_to_be_issued_or_safe_to_make(string variable, VariableOrigin origin) =>
        Assert.Equal(origin, KnownServices.OriginOf(variable));

    [Fact]
    public void A_very_long_name_is_unknown() =>
        Assert.Equal(VariableOrigin.Unknown, KnownServices.OriginOf("SESSION_SECRET" + new string('X', 1_000_000)));

    /// <summary>The website comes first, even where a field is named for another service.</summary>
    [Theory]
    [InlineData("https://dashboard.stripe.com", "GITHUB_TOKEN", "Stripe")]
    [InlineData("https://console.aws.amazon.com", "", "AWS")]
    [InlineData("https://amazon.com", "", "amazon.com")]
    [InlineData("https://shop.acme.com", "STRIPE_SECRET_KEY", "acme.com")]
    [InlineData("https://stripe.com.evil.io", "", "evil.io")]
    [InlineData("http://localhost:8080", "STRIPE_SECRET_KEY", "Stripe")]
    [InlineData(null, "STRIPE_SECRET_KEY", "Stripe")]
    [InlineData(null, "STRIPE_SECRET_KEY,STRIPE_WEBHOOK_SECRET,OTHER", "Stripe")]
    [InlineData(null, "STRIPE_SECRET_KEY,GITHUB_TOKEN", null)]
    [InlineData(null, "STRIPE_KEY_FOR_ACME", null)]
    [InlineData(null, "", null)]
    public void An_items_service_is_its_websites_then_its_fields(string? url, string fields, string? service) =>
        Assert.Equal(service, KnownServices.Of(Item(url, fields)));

    [Fact]
    public void The_field_searched_for_decides_between_two_services()
    {
        var item = Item(null, "STRIPE_SECRET_KEY,GITHUB_TOKEN,OTHER");

        Assert.Equal("GitHub", KnownServices.Of(item, "GITHUB_TOKEN"));
        Assert.Null(KnownServices.Of(item, "OTHER"));
    }

    /// <summary>The notes check moves a token into a field whose name the same list then recognises.</summary>
    [Fact]
    public void Every_token_moves_into_a_variable_its_service_issues() =>
        Assert.All(TokenPrefixes.Known, token => Assert.Equal(VariableOrigin.Issued, KnownServices.OriginOf(token.Kind.Field)));

    private static IndexedEntry Item(string? url, string fields) =>
        new(
            new ListedEntry(new EntryName("Work", "Item"), ["password", .. fields.Split(',', StringSplitOptions.RemoveEmptyEntries)], []),
            ItemKind.ApiKey,
            url is not null && WebOrigin.TryReadItem(url, out var origin) ? origin : null,
            null);
}
