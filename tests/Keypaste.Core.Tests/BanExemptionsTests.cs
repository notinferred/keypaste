using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The architecture rules the compiler holds through each project's <c>BannedSymbols.txt</c> are switched off only where
/// this list says, and KeePassLib is reachable only from Core's <c>Internal/</c>.
/// </summary>
/// <remarks>
/// A <c>#pragma</c>, a <c>SuppressMessage</c>, a <c>NoWarn</c> or an <c>.editorconfig</c> severity would turn a ban off
/// without the compiler saying so, so every mention of RS0030 is read from the source. A new exemption is a change to this list.
/// </remarks>
[Trait("Level", "Rules")]
public sealed class BanExemptionsTests
{
    private const string _disable = "#pragma warning disable RS0030";

    private const string _restore = "#pragma warning restore RS0030";

    private const string _alias = "extern alias KeePass;";

    private static readonly Dictionary<string, int> _exemptions = new(StringComparer.Ordinal)
    {
        ["src/Keypaste.Cli/CliContext.cs"] = 1,
        ["src/Keypaste.Cli/Commands/AccountCommand.cs"] = 1,
        ["src/Keypaste.Cli/Commands/ShareCommand.cs"] = 1,
        ["src/Keypaste.Cli/Commands/ShareOpenCommand.cs"] = 1,
        ["src/Keypaste.Cli/Commands/UpdateCommand.cs"] = 1,
        ["src/Keypaste.Cli/Program.cs"] = 1,
        ["src/Keypaste.Cli/VaultValue.cs"] = 1,
        ["src/Keypaste.Core/CrashReports/CrashSender.cs"] = 1,
        ["src/Keypaste.Core/Online/AccountClient.cs"] = 1,
        ["src/Keypaste.Core/Online/AccountSignIn.cs"] = 1,
        ["src/Keypaste.Core/Online/InternetAccess.cs"] = 1,
        ["src/Keypaste.Core/Online/ShareClient.cs"] = 1,
        ["src/Keypaste.Core/Online/ShareOpening.cs"] = 1,
        ["src/Keypaste.Core/Online/ShareService.cs"] = 1,
        ["src/Keypaste.Core/SiteIcons/SiteIconClient.cs"] = 1,
        ["src/Keypaste.Core/Updates/UpdateClient.cs"] = 1,
        ["src/Keypaste.Desktop/App.axaml.cs"] = 1,
        ["src/Keypaste.Desktop/AppTray.cs"] = 1,
        ["src/Keypaste.Desktop/Clipboard/AvaloniaClipboard.cs"] = 2,
        ["src/Keypaste.Desktop/Controls/WindowBackdrop.cs"] = 1,
        ["src/Keypaste.Desktop/CrashReporting.cs"] = 2,
        ["src/Keypaste.Desktop/DiagnosticsRelaunch.cs"] = 1,
        ["src/Keypaste.Desktop/Platform/OpenerProcess.cs"] = 1,
        ["src/Keypaste.Desktop/Platform/PlatformWebLauncher.cs"] = 1,
        ["src/Keypaste.Desktop/Session/SessionHost.cs"] = 1,
        ["src/Keypaste.Desktop/SiteIcons.cs"] = 1,
        ["src/Keypaste.Desktop/ViewModels/Items/EntryAttachmentRow.cs"] = 1,
        ["src/Keypaste.Desktop/ViewModels/Items/EntryAttachmentsViewModel.cs"] = 9,
        ["src/Keypaste.Desktop/ViewModels/Items/EntryDetailViewModel.cs"] = 1,
        ["src/Keypaste.Desktop/ViewModels/Security/RecommendationsViewModel.cs"] = 1,
        ["src/Keypaste.Desktop/ViewModels/Shell/AppUpdates.cs"] = 1,
        ["src/Keypaste.Desktop/ViewModels/Shell/ShellViewModel.cs"] = 4,
        ["src/Keypaste.Model/InvariantUpper.cs"] = 1,
    };

    [Fact]
    public void Bans_are_switched_off_only_where_listed() => Assert.Equal(_exemptions, Exemptions(Sources()));

    /// <summary>A positional record's <c>Deconstruct</c> gives its properties out under a name no ban sees.</summary>
    [Fact]
    public void No_property_the_command_line_may_not_read_is_deconstructed()
    {
        var banned = File.ReadAllLines(Path.Combine(VendoredWordList.RepoRoot(), "src", "Keypaste.Cli", "BannedSymbols.txt"))
            .Where(line => line.StartsWith("P:", StringComparison.Ordinal))
            .Select(line => line[2..line.IndexOf(';', StringComparison.Ordinal)])
            .Select(name =>
            {
                var assembly = name.StartsWith("Keypaste.Model.", StringComparison.Ordinal) ? typeof(EntryName).Assembly : typeof(Vault).Assembly;
                return (Type: assembly.GetType(name[..name.LastIndexOf('.')], throwOnError: true)!, Property: name[(name.LastIndexOf('.') + 1)..]);
            })
            .ToList();

        Assert.NotEmpty(banned);
        Assert.Empty(banned.Where(each => each.Type.GetMethod("Deconstruct")?.GetParameters().Any(parameter => parameter.Name == each.Property) == true).Select(each => $"{each.Type.Name}.{each.Property}"));
    }

    /// <summary>An agent reaches keypaste through the bridge, and a page through the relay, so neither may read the token that makes links as the person.</summary>
    [Fact]
    public void The_bridge_and_the_relay_cannot_reach_the_keypaste_account()
    {
        var root = VendoredWordList.RepoRoot();
        var noVault = File.ReadAllLines(Path.Combine(root, "src", "BannedSymbols.NoVault.txt"));
        var props = File.ReadAllText(Path.Combine(root, "src", "Directory.Build.props"));

        Assert.Contains(noVault, line => line.StartsWith("T:Keypaste.Core.Online.AccountStore;", StringComparison.Ordinal));
        Assert.Contains(noVault, line => line.StartsWith("T:Keypaste.Core.Online.AccountSignIn;", StringComparison.Ordinal));
        foreach (var project in new[] { "Keypaste.Mcp", "Keypaste.Browser" })
        {
            Assert.Matches($@"'{project}'"">[^<]*\bNoVault\b", props);
            Assert.DoesNotContain(Exemptions(Sources()).Keys, path => path.StartsWith($"src/{project}/", StringComparison.Ordinal));
        }
    }

    /// <summary>Logs and answers to agents are written outside the app's own code, which alone shows the person where a vault is.</summary>
    [Fact]
    public void Only_the_app_reads_a_known_vaults_path()
    {
        var root = VendoredWordList.RepoRoot();
        var props = File.ReadAllText(Path.Combine(root, "src", "Directory.Build.props"));

        Assert.StartsWith("P:Keypaste.Access.KnownVault.Path;", File.ReadAllText(Path.Combine(root, "src", "BannedSymbols.NoVaultPath.txt")), StringComparison.Ordinal);
        Assert.All(new[] { "Keypaste.Core", "Keypaste.Cli", "Keypaste.Mcp", "Keypaste.Browser", "Keypaste.Messages", "Keypaste.Model", "Keypaste.Projects", "Keypaste.Access" }, project => Assert.Matches($@"'{project}'"">[^<]*\bNoVaultPath\b", props));
    }

    [Fact]
    public void Nothing_else_mentions_the_ban() => Assert.Empty(OtherMentions(Sources()));

    [Fact]
    public void Only_Core_Internal_declares_the_KeePassLib_alias()
    {
        var declaring = Sources().Where(source => source.Text.Contains(_alias, StringComparison.Ordinal)).Select(source => source.Path).ToList();

        Assert.Contains("src/Keypaste.Core/Internal/KeePassInterop.cs", declaring);
        Assert.All(declaring, path => Assert.StartsWith("src/Keypaste.Core/Internal/", path, StringComparison.Ordinal));
    }

    [Fact]
    public void An_added_exemption_or_silencing_is_found()
    {
        var sources = Sources();
        Assert.True(sources.Count > 300, $"only {sources.Count} files were read");

        Assert.NotEqual(_exemptions, Exemptions([.. sources, ("src/Keypaste.Desktop/ViewModels/Probe.cs", _disable + "\n")]));
        Assert.NotEmpty(OtherMentions([("src/Keypaste.Desktop/Keypaste.Desktop.csproj", "<NoWarn>$(NoWarn);RS0030</NoWarn>")]));
        Assert.NotEmpty(OtherMentions([(".editorconfig", "dotnet_diagnostic.RS0030.severity = none")]));
        Assert.NotEmpty(OtherMentions([("src/Keypaste.Desktop/Probe.cs", "[SuppressMessage(\"ApiDesign\", \"RS0030\")]")]));
    }

    private static Dictionary<string, int> Exemptions(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Select(source => (source.Path, Count: source.Text.Split('\n').Count(line => line.TrimStart().StartsWith(_disable, StringComparison.Ordinal))))
            .Where(source => source.Count > 0)
            .ToDictionary(source => source.Path, source => source.Count, StringComparer.Ordinal);

    private static IEnumerable<string> OtherMentions(IEnumerable<(string Path, string Text)> sources) =>
        sources.SelectMany(source => source.Text.Split('\n')
            .Where(line => line.Contains("RS0030", StringComparison.Ordinal))
            .Where(line => !line.TrimStart().StartsWith(_disable, StringComparison.Ordinal) && !line.TrimStart().StartsWith(_restore, StringComparison.Ordinal))
            .Select(line => $"{source.Path}: {line.Trim()}"));

    /// <summary>Every source, project and analyzer setting in <c>src</c>, and the repository's own build and style files.</summary>
    private static List<(string Path, string Text)> Sources()
    {
        var root = VendoredWordList.RepoRoot();
        string[] patterns = ["*.cs", "*.csproj", "*.props", "*.targets", "*.txt", "*.editorconfig", "*.globalconfig"];

        return [.. patterns
            .SelectMany(pattern => Directory.EnumerateFiles(Path.Combine(root, "src"), pattern, SearchOption.AllDirectories))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Concat(new[] { ".editorconfig", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" }.Select(file => Path.Combine(root, file)))
            .Select(path => (Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllText(path)))];
    }
}
