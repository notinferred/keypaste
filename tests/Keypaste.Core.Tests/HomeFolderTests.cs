using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A path is written from <c>~</c> in the home folder and under it, by this platform's case rule for file names, and nowhere else.</summary>
[Trait("Level", "Unit")]
public sealed class HomeFolderTests
{
    private static readonly string _home = Path.Combine(Path.GetTempPath(), "People", "ada");

    [Fact]
    public void The_home_folder_and_what_is_under_it_are_written_from_a_tilde()
    {
        var under = Path.Combine("vaults", "main.kdbx");

        Assert.Equal("~", HomeFolder.Shorten(_home, _home));
        Assert.Equal("~" + Path.DirectorySeparatorChar + under, HomeFolder.Shorten(Path.Combine(_home, under), _home));
        Assert.Equal("~" + Path.DirectorySeparatorChar + under, HomeFolder.Shorten(Path.Combine(_home, under), _home + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void A_folder_whose_name_only_starts_like_it_and_no_home_change_nothing()
    {
        var beside = _home + "-old";

        Assert.Equal(beside, HomeFolder.Shorten(beside, _home));
        Assert.Equal(_home, HomeFolder.Shorten(_home, null));
        Assert.Equal(_home, HomeFolder.Shorten(_home, string.Empty));
    }

    [Fact]
    public void Another_case_is_the_same_folder_except_on_Linux()
    {
        var cased = Path.Combine(_home.ToUpperInvariant(), "Main.kdbx");

        Assert.Equal(OperatingSystem.IsLinux() ? cased : "~" + Path.DirectorySeparatorChar + "Main.kdbx", HomeFolder.Shorten(cased, _home));
    }
}
