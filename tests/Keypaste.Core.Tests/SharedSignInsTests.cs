using System.Security.Cryptography;
using Keypaste.Core.Browser;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The bundled library of sites that share one sign-in (THREATS.md T-70): the vendored file is the pinned one, a shared group
/// joins its sites both ways, a one-way pair only from its old site to its new one, and a domain covers its subdomains alone.
/// </summary>
[Trait("Level", "Unit")]
public sealed class SharedSignInsTests
{
    [Fact]
    public void The_vendored_file_is_the_pinned_one_and_every_group_is_loaded()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(PasswordRulesTests.VendoredRules())!, "shared-credentials.json"));

        Assert.Equal(SharedSignIns.Digest, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Equal(161, SharedSignIns.Count);
    }

    [Theory]
    [InlineData("envato.com", "themeforest.net", "themeforest.net")]
    [InlineData("account.envato.com", "www.themeforest.net", "themeforest.net")]
    [InlineData("themeforest.net", "envato.com", "envato.com")]
    [InlineData("a2hosting.com", "hosting.com", "hosting.com")]
    public void A_group_joins_an_item_s_site_to_the_page_s(string item, string page, string joined) =>
        Assert.Equal(joined, SharedSignIns.Joining(item, page));

    [Theory]
    [InlineData("hosting.com", "a2hosting.com")]
    [InlineData("envato.com", "themeforest.net.evil.example")]
    [InlineData("envato.com", "notthemeforest.net")]
    [InlineData("example.com", "example.org")]
    public void Nothing_else_is_joined(string item, string page) =>
        Assert.Null(SharedSignIns.Joining(item, page));
}
