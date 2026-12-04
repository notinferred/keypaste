using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The favorite tag: keypaste writes <c>favorite</c> and reads it in any case, since other apps and earlier imports wrote <c>Favorite</c>.</summary>
[Trait("Level", "Unit")]
public sealed class FavoritesTests
{
    [Fact]
    public void The_favorite_tag_is_read_in_any_case_and_no_other_tag_is()
    {
        Assert.Equal("favorite", Favorites.Tag);
        Assert.True(Favorites.AreFavorite(["work", "Favorite"]));
        Assert.True(Favorites.IsFavoriteTag("FAVORITE"));
        Assert.False(Favorites.AreFavorite(["favorites", "fav"]));
    }
}
