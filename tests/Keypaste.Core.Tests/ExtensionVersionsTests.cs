using Keypaste.Core.Browser;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The extension's version as it reports it: read as a browser's manifest writes one, and compared with what the app expects.</summary>
[Trait("Level", "Unit")]
public sealed class ExtensionVersionsTests
{
    [Theory]
    [InlineData("1", "1.0.0.0")]
    [InlineData("1.0.3", "1.0.3.0")]
    [InlineData("1.0.3.7", "1.0.3.7")]
    [InlineData("65535.0.0.0", "65535.0.0.0")]
    [InlineData("0.0.1", "0.0.1.0")]
    public void A_manifest_version_is_one_to_four_numbers(string text, string read)
    {
        Assert.True(ExtensionVersions.TryParse(text, out var version));
        Assert.Equal(Version.Parse(read), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.0.3-beta")]
    [InlineData("1..3")]
    [InlineData("1.0.3.")]
    [InlineData("1.0.3.4.5")]
    [InlineData("123456")]
    [InlineData("65536")]
    [InlineData("01.2")]
    [InlineData("v1.0.3")]
    [InlineData(" 1.0.3")]
    [InlineData("١.٠.٣")]
    public void Anything_else_is_no_version(string? text) => Assert.False(ExtensionVersions.TryParse(text, out _));

    [Fact]
    public void An_extension_older_than_expected_is_behind_and_one_as_new_is_not()
    {
        var expected = ExtensionVersions.Shown(ExtensionVersions.Expected);
        var older = new Version(ExtensionVersions.Expected.Major, ExtensionVersions.Expected.Minor, ExtensionVersions.Expected.Build - 1);

        Assert.True(ExtensionVersions.IsBehind(older.ToString(3)));

        // One too old to report counts as behind only once keypaste expects a version that reports itself.
        Assert.Equal(ExtensionVersions.FirstReporting <= ExtensionVersions.Expected, ExtensionVersions.IsBehind(string.Empty));
        Assert.False(ExtensionVersions.IsBehind(expected));
        Assert.False(ExtensionVersions.IsBehind(expected + ".1"));
        Assert.Equal("1.0.3", ExtensionVersions.Shown(new Version(1, 0, 3, 0)));
        Assert.Equal("1.0.3.1", ExtensionVersions.Shown(new Version(1, 0, 3, 1)));
    }

    /// <summary>Either build on the extension's main branch may be ahead of the version available in all three stores.</summary>
    [Theory]
    [InlineData("manifest_chromium.json")]
    [InlineData("manifest_firefox.json")]
    public void The_extension_pinned_beside_the_app_is_at_least_the_version_it_expects(string file)
    {
        var manifest = Path.Combine(VendoredWordList.RepoRoot(), "extension", "dist", file);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));

        Assert.True(ExtensionVersions.TryParse(document.RootElement.GetProperty("version").GetString(), out var pinned));
        Assert.True(pinned >= ExtensionVersions.Expected, $"keypaste expects extension {ExtensionVersions.Expected} and pins {pinned} in {file}");
    }
}
