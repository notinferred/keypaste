using Keypaste.Core.Web;
using Xunit;

namespace Keypaste.Core.Tests.SiteIcons;

/// <summary>What of an item's web address may be asked for: the website's registered name, or nothing.</summary>
[Trait("Level", "Unit")]
public sealed class IconSiteTests
{
    [Theory]
    [InlineData("https://github.com", "github.com", "github.com")]
    [InlineData("github.com/login?next=/me#top", "github.com", "github.com")]
    [InlineData("HTTPS://GitHub.COM:8443/a/b", "github.com", "github.com")]
    [InlineData("https://mail.google.com/mail/u/0", "mail.google.com", "google.com")]
    [InlineData("https://acme-payroll.zendesk.com", "acme-payroll.zendesk.com", "zendesk.com")]
    [InlineData("https://www.amazon.co.uk", "www.amazon.co.uk", "amazon.co.uk")]
    [InlineData("https://github.io", "github.io", "github.io")]
    public void A_website_is_its_registered_name(string address, string host, string site) =>
        Assert.Equal((host, site), IconSite.Of(address));

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("postgres://db.example.com/app")]
    [InlineData("https://sam:pw@example.com")]
    [InlineData("{REF:U@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}")]
    [InlineData("http://192.168.1.1")]
    [InlineData("http://8.8.8.8")]
    [InlineData("http://010.0.0.1")]
    [InlineData("http://0x7f000001")]
    [InlineData("http://[::1]:3000")]
    [InlineData("http://[2001:db8::1]")]
    [InlineData("http://localhost:3000")]
    [InlineData("http://app.localhost")]
    [InlineData("http://nas")]
    [InlineData("http://router/")]
    [InlineData("http://printer.local")]
    [InlineData("https://payroll.acme.internal")]
    [InlineData("https://vault.home.arpa")]
    [InlineData("https://nas.lan")]
    [InlineData("https://wiki.corp")]
    [InlineData("https://box.home")]
    [InlineData("https://intranet.acme.test")]
    [InlineData("https://1.168.192.in-addr.arpa")]
    [InlineData("http://duckduckgogg42xjoc72x3sjasowoarfbgcmvfimaftt6twagswzczad.onion")]
    [InlineData("http://fritz.box")]
    [InlineData("https://192-168-1-2.abcdef.plex.direct:32400")]
    [InlineData("https://com")]
    [InlineData("https://co.uk")]
    [InlineData("https://someone.github.io")]
    [InlineData("https://files.s3.amazonaws.com")]
    [InlineData("https://example.com.")]
    [InlineData("https://ex..ample.com")]
    [InlineData("https://gіthub.com")]
    public void Nothing_is_asked_for_a_name_of_ones_own_network_an_address_or_a_platforms_tenant(string address) =>
        Assert.Null(IconSite.Of(address));

    [Theory]
    [InlineData("https://github.com.evil.example.com", "example.com")]
    [InlineData("https://xn--gthub-n4a.com", "xn--gthub-n4a.com")]
    [InlineData("https://github.co", "github.co")]
    [InlineData("https://github-com.dev", "github-com.dev")]
    public void A_name_dressed_as_another_is_only_ever_itself(string address, string site)
    {
        Assert.Equal(site, IconSite.Of(address)?.Site);
        Assert.NotEqual("github.com", IconSite.Of(address)?.Site);
    }

    [Theory]
    [InlineData("github.com", true)]
    [InlineData("mail.google.com", false)]
    [InlineData("GitHub.com", false)]
    [InlineData("github.com/login", false)]
    [InlineData("github.com:8443", false)]
    [InlineData("../github.com", false)]
    [InlineData("github.com?x=1", false)]
    [InlineData("nas", false)]
    [InlineData("", false)]
    public void Only_a_registered_name_goes_in_a_request(string text, bool isSite) => Assert.Equal(isSite, IconSite.IsSite(text));
}
