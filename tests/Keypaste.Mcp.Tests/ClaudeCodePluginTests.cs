using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// The Claude Code plugin carries only a skill: setup and Connect register the bridge by absolute path, so the plugin
/// starts nothing, and the marketplace's pinned tag alone decides which copy people install.
/// </summary>
public sealed partial class ClaudeCodePluginTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Plugin => Path.Combine(RepoRoot(), "packaging", "claude-code");

    private static string Skill => File.ReadAllText(Path.Combine(Plugin, "skills", "use-keypaste", "SKILL.md"));

    [GeneratedRegex(@"`(?<name>[a-z]+(?:_[a-z]+)*)`")]
    private static partial Regex BacktickedWord();

    [Fact]
    public void ThePluginIsNamedKeypasteAndCarriesNoVersionServerOrHook()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Plugin, ".claude-plugin", "plugin.json")));
        var root = manifest.RootElement;

        Assert.Equal("keypaste", root.GetProperty("name").GetString());
        Assert.False(root.TryGetProperty("version", out _), "a version here would override the marketplace's pinned tag");
        Assert.False(root.TryGetProperty("mcpServers", out _), "the plugin must not register the bridge");
        Assert.False(root.TryGetProperty("hooks", out _));
        Assert.False(File.Exists(Path.Combine(Plugin, ".mcp.json")), "the plugin must not register the bridge");
        Assert.False(Directory.Exists(Path.Combine(Plugin, "hooks")));
    }

    [Fact]
    public void TheSkillSaysWhenItApplies()
    {
        var frontmatter = Regex.Match(Skill, @"\A---\n(?<body>.*?)\n---\n", RegexOptions.Singleline);

        Assert.True(frontmatter.Success, "SKILL.md has no frontmatter");
        Assert.Matches(@"(?m)^description: \S", frontmatter.Groups["body"].Value);
        Assert.DoesNotContain("allowed-tools", frontmatter.Groups["body"].Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryToolTheSkillNamesIsOneTheBridgeOffers()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync("--allow-run");
        var offered = (await client.ListToolsAsync(cancellationToken: Token)).Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal);

        string[] named = [.. BacktickedWord().Matches(Skill).Select(match => match.Groups["name"].Value)];

        Assert.NotEmpty(named);
        Assert.All(named, name => Assert.Contains(name, offered));
    }

    private static string RepoRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "keypaste.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar))
                ?? throw new InvalidOperationException("keypaste.slnx not found above the test's directory");
        }

        return directory;
    }
}
