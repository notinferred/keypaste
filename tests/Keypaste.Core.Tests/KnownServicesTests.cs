using Keypaste.Core.Recommendations;
using Keypaste.Core.Web;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a website or a variable's exact name says of the service behind it.</summary>
[Trait("Level", "Unit")]
public sealed class KnownServicesTests
{
    [Theory]
    [InlineData("STRIPE_SECRET_KEY", "Stripe")]
    [InlineData("AWS_SECRET_ACCESS_KEY", "AWS")]
    [InlineData("STRIPE_SECRET_KEY_OLD", null)]
    [InlineData("stripe_secret_key", null)]
    [InlineData(" STRIPE_SECRET_KEY", null)]
    [InlineData("STRIPE_SECRET_KEY\n", null)]
    [InlineData("STRIPE_SECRET_KEY\",\"service\":\"AWS", null)]
    [InlineData("", null)]
    public void Only_a_variable_known_whole_names_its_service(string variable, string? service) =>
        Assert.Equal(service, KnownServices.OfVariable(variable));

    [Fact]
    public void A_very_long_name_names_none() =>
        Assert.Null(KnownServices.OfVariable("STRIPE_SECRET_KEY" + new string('X', 1_000_000)));

    /// <summary>The website comes before the fields. One no known service answers at says nothing its own address does not.</summary>
    [Theory]
    [InlineData("https://dashboard.stripe.com", "GITHUB_TOKEN", "Stripe")]
    [InlineData("https://console.aws.amazon.com", "", "AWS")]
    [InlineData("https://amazon.com", "", null)]
    [InlineData("https://shop.acme.com", "STRIPE_SECRET_KEY", null)]
    [InlineData("https://stripe.com.evil.io", "", null)]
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
        Assert.Equal("Stripe", KnownServices.Of(Item("https://stripe.com", "OTHER"), "OTHER"));
    }

    [Theory]
    [InlineData("https://dashboard.stripe.com")]
    [InlineData("https://shop.acme.com")]
    [InlineData(null)]
    public void The_variable_searched_for_wins_over_the_website(string? url) =>
        Assert.Equal("GitHub", KnownServices.Of(Item(url, "GITHUB_TOKEN,STRIPE_SECRET_KEY"), "GITHUB_TOKEN"));

    /// <summary>The notes check moves a token into a field whose name the same list then recognises.</summary>
    [Fact]
    public void Every_token_moves_into_a_variable_its_service_issues() =>
        Assert.All(TokenPrefixes.Known, token => Assert.NotNull(KnownServices.OfVariable(token.Kind.Field)));

    private static IndexedEntry Item(string? url, string fields) =>
        new(
            new ListedEntry(new EntryName("Work", "Item"), ["password", .. fields.Split(',', StringSplitOptions.RemoveEmptyEntries)], []),
            ItemKind.ApiKey,
            url is not null && WebOrigin.TryReadItem(url, out var origin) ? origin : null,
            null);
}
