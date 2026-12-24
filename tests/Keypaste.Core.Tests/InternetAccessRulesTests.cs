using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Offline mode holds because every request goes over a transport <c>InternetAccess</c> makes. A client that opened a connection
/// of its own would send while it is on, so nothing else in <c>src</c> may name what opens one.
/// </summary>
/// <remarks>Read from the source rather than the ban lists, since the files that talk to a service switch those off.</remarks>
[Trait("Level", "Rules")]
public sealed partial class InternetAccessRulesTests
{
    private const string _access = "src/Keypaste.Core/Online/InternetAccess.cs";

    [Fact]
    public void Only_InternetAccess_opens_a_connection_to_the_internet() =>
        Assert.Equal([_access], Opening(Sources()));

    /// <summary>What a test hands a client in place of the internet is held too, so a screen's test proves what the app does.</summary>
    [Theory]
    [InlineData("src/Keypaste.Desktop/ViewModels/Shell/ShellViewModel.cs", "internet.Over(given)")]
    [InlineData("src/Keypaste.Desktop/CrashReporting.cs", "Internet.Over(_transport())")]
    [InlineData("src/Keypaste.Cli/CliContext.cs", "Internet.Over(given)")]
    public void A_transport_given_in_place_of_the_internet_is_held_too(string file, string held) =>
        Assert.Contains(held, Sources().Single(source => source.Path == file).Text, StringComparison.Ordinal);

    /// <summary>The icon library is asked by itself, unlike what a person presses, so only the program people run is composed with it.</summary>
    [Fact]
    public void Only_the_shipped_program_asks_the_icon_library_itself()
    {
        Assert.Equal(["src/Keypaste.Desktop/Program.cs"], Naming(Sources(), "SiteIcons.FromLibrary"));
        Assert.Equal(["src/Keypaste.Desktop/SiteIcons.cs"], Naming(Sources(), "SiteIconClient.Library"));

        // The driver's launch --online starts only behind a listener on this computer.
        var tests = Sources("tests").Where(source => source.Path != "tests/Keypaste.Core.Tests/InternetAccessRulesTests.cs").ToList();
        Assert.Equal(["tests/Keypaste.AppDriver/AppLaunch.cs"], Naming(tests, "SiteIcons.FromLibrary"));
        Assert.Empty(Naming(tests, "SiteIconClient.Library"));
        Assert.Empty(Naming(tests, "https://icons.notinferred.com/"));
    }

    [Theory]
    [InlineData("using var http = new HttpClient();")]
    [InlineData("HttpClient http = new();")]
    [InlineData("new HttpClientHandler()")]
    [InlineData("new SocketsHttpHandler()")]
    [InlineData("SocketsHttpHandler handler = new();")]
    [InlineData("new ClientWebSocket()")]
    [InlineData("new TcpClient(host, 443)")]
    [InlineData("new UdpClient()")]
    [InlineData("await Dns.GetHostAddressesAsync(host)")]
    [InlineData("WebRequest.Create(address)")]
    [InlineData("new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)")]
    [InlineData("new Socket(SocketType.Stream, ProtocolType.Tcp)")]
    [InlineData("new Ping()")]
    [InlineData("X509RevocationMode.Online")]
    [InlineData("Process.Start(\"curl\", address)")]
    [InlineData("Process.Start(\"/usr/bin/curl\", address)")]
    [InlineData("private readonly HttpClient _http = new();")]
    [InlineData("internal HttpClient Http { get; } = new();")]
    [InlineData("private readonly Socket _socket = new(SocketType.Stream, ProtocolType.Tcp);")]
    [InlineData("Activator.CreateInstance(type)")]
    [InlineData("XDocument.Load(address)")]
    [InlineData("XElement.Load(address)")]
    [InlineData("XmlReader.Create(address)")]
    [InlineData("new XmlUrlResolver()")]
    [InlineData("new X509Chain()")]
    [InlineData("new NamedPipeClientStream(\"server\", name)")]
    public void A_sender_that_goes_round_it_is_found(string line)
    {
        var sources = Sources();
        Assert.True(sources.Count > 300, $"only {sources.Count} files were read");

        Assert.Equal([_access, "src/Keypaste.Desktop/Probe.cs"], Opening([.. sources, ("src/Keypaste.Desktop/Probe.cs", line)]));
    }

    private static List<string> Opening(IEnumerable<(string Path, string Text)> sources) =>
        [.. sources.Where(source => Opens().IsMatch(source.Text)).Select(source => source.Path).Order(StringComparer.Ordinal)];

    [GeneratedRegex(
        @"\b(SocketsHttpHandler|HttpClientHandler|WinHttpHandler|ClientWebSocket|TcpClient|UdpClient|QuicConnection|QuicListener|WebRequest|HttpWebRequest|WebClient|SmtpClient|Ping)\b"
        + @"|new HttpClient\s*(\(\)|\{)|\bHttpClient\s+\w+\s*(\{[^}]*\}\s*)?=\s*new\(\)|\bDns\.|AddressFamily\.InterNetwork|\bSocket\s+\w+\s*(\{[^}]*\}\s*)?=\s*new\((?!AddressFamily\.Unix\b)|new Socket\((?!AddressFamily\.Unix\b)|X509RevocationMode\.Online|\bX509Chain\b"
        + @"|\bActivator\.CreateInstance|\b(XDocument|XElement)\.Load|\bXmlReader\.Create\([\w""]|\bXmlUrlResolver\b|new NamedPipeClientStream\(""(?!\."")|""([^""\s]*[/\\])?(curl|wget)(\.exe)?""")]
    private static partial Regex Opens();

    private static List<string> Naming(IEnumerable<(string Path, string Text)> sources, string name) =>
        [.. sources.Where(source => source.Text.Contains(name, StringComparison.Ordinal)).Select(source => source.Path).Order(StringComparer.Ordinal)];

    private static List<(string Path, string Text)> Sources(string folder = "src")
    {
        var root = VendoredWordList.RepoRoot();

        return [.. Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Select(path => (Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllText(path)))];
    }
}
