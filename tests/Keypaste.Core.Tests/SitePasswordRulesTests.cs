using System.Security.Cryptography;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The bundled site rules: the vendored file is the pinned one, and a host finds its own rules or its parent domain's, never a public suffix's.</summary>
[Trait("Level", "Unit")]
public sealed class SitePasswordRulesTests
{
    [Fact]
    public void The_vendored_file_is_the_pinned_one_and_every_site_is_loaded()
    {
        var bytes = File.ReadAllBytes(PasswordRulesTests.VendoredRules());

        Assert.Equal(SitePasswordRules.Digest, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Equal(478, SitePasswordRules.All.Count);
    }

    [Theory]
    [InlineData("apple.com", "apple.com")]
    [InlineData("Apple.COM.", "apple.com")]
    [InlineData("idmsa.apple.com", "apple.com")]
    [InlineData("https://appleid.apple.com/sign-in?x=1", "apple.com")]
    [InlineData("account.xiaomi.com", "account.xiaomi.com")]
    public void A_host_finds_its_own_rules_or_its_parent_domain_s(string site, string domain)
    {
        Assert.True(SitePasswordRules.TryFind(site, out var found, out var rules));
        Assert.Equal(domain, found);
        Assert.Equal(SitePasswordRules.All[domain], rules);
    }

    [Theory]
    [InlineData("example.org")]
    [InlineData("apple.com.evil.example")]
    [InlineData("com")]
    [InlineData("")]
    [InlineData("not a url://")]
    public void A_host_with_no_rules_finds_none(string site)
    {
        Assert.False(SitePasswordRules.TryFind(site, out _, out _));
    }
}
