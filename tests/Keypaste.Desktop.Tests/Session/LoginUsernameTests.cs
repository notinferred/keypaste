using Keypaste.Core.Browser;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>Usernames as the app compares them before a login is saved with nobody asked.</summary>
/// <remarks>Here and not in Keypaste.Core.Tests, which runs without ICU, where no Unicode form is told from another.</remarks>
[Trait("Level", "Unit")]
public sealed class LoginUsernameTests
{
    [Theory]
    [InlineData("dana", "DANA ")]
    [InlineData("dana", "\uFF44\uFF41\uFF4E\uFF41")]
    [InlineData("dana", "da\u200Bna\uFEFF")]
    [InlineData("zo\u00EB", "zoe\u0308")]
    public void One_username_spelled_two_ways_is_one(string one, string other) => Assert.True(LoginUsername.AreSame(one, other));

    [Theory]
    [InlineData("dana", "sam")]
    [InlineData("zoe", "zo\u00EB")]
    public void Two_usernames_are_two(string one, string other) => Assert.False(LoginUsername.AreSame(one, other));

    [Theory]
    [InlineData("")]
    [InlineData(" \u200B")]
    public void One_that_shows_nothing_is_blank(string username) => Assert.True(LoginUsername.IsBlank(username));

    [Theory]
    [InlineData("dana\uFFFE")]
    [InlineData("dana\uFDD0")]
    [InlineData("dana\U0001FFFF")]
    public void One_that_is_not_text_is_neither_the_same_nor_another(string username)
    {
        Assert.False(LoginUsername.IsText(username));
        Assert.False(LoginUsername.IsBlank(username));
        Assert.Null(LoginUsername.AreSame(username, "dana"));
    }
}
