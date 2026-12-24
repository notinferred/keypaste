using System.Net;
using System.Runtime.CompilerServices;
using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>Keeps every test of this process off the internet: a request none of its fakes takes finds no connection, as with no network.</summary>
/// <remarks>keypaste's transports go through the system's proxy, so the one set here refuses them all. Servers on this computer are still reached.</remarks>
internal static class NoInternet
{
    [ModuleInitializer]
    internal static void Apply() => HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:1", BypassOnLocal: true);
}

/// <summary>What a test that gives the app no fake service would send never leaves this computer.</summary>
[Trait("Level", "Unit")]
public sealed class NoInternetTests
{
    /// <summary>Asked of a name that never exists, so nothing is reached even where the refusal is missing; the name's lookup would then be what fails.</summary>
    [Theory]
    [InlineData("https://keypaste.invalid/")]
    [InlineData("http://keypaste.invalid/")]
    public async Task The_apps_transport_is_refused_before_a_name_is_looked_up(string address)
    {
        using var transport = ShareClient.CreateTransport(new InternetAccess(() => false));
        using var client = new HttpClient(transport);

        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri(address), TestContext.Current.CancellationToken));

        Assert.Equal(HttpRequestError.ConnectionError, refused.HttpRequestError);
    }

    [Fact]
    public void The_real_services_are_refused_and_this_computers_servers_are_not()
    {
        Assert.False(HttpClient.DefaultProxy.IsBypassed(ShareEndpoint.Default));
        Assert.True(HttpClient.DefaultProxy.IsBypassed(new Uri("http://127.0.0.1:8080/")));
    }
}
