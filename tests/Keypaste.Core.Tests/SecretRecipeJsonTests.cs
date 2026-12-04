using System.Text.Json;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A recipe as JSON, which an item's remembered settings and a terminal's edit to the vault's holder both use: every
/// setting survives the round trip, and a recipe a 1.0 holder could not honour never reads to one as a plainer recipe.
/// </summary>
[Trait("Level", "Unit")]
public sealed class SecretRecipeJsonTests
{
    public static TheoryData<string> Recipes => new()
    {
        "default",
        "custom-characters",
        "words",
        "custom-words",
    };

    [Theory]
    [MemberData(nameof(Recipes))]
    public void Every_setting_survives_the_round_trip(string which)
    {
        var recipe = Recipe(which);

        Assert.True(SecretRecipeJson.TryRead(SecretRecipeJson.Write(recipe), out var read));
        Assert.Equal(recipe, read);
    }

    /// <summary>A 1.0 holder reads only <c>characters</c> and <c>words</c>, so a recipe it would generate wrongly carries a kind it refuses.</summary>
    [Theory]
    [InlineData("default", "characters")]
    [InlineData("words", "words")]
    [InlineData("custom-characters", "custom-characters")]
    [InlineData("custom-words", "custom-words")]
    public void A_recipe_newer_than_1_0_is_written_with_a_kind_1_0_refuses(string which, string kind)
    {
        using var written = JsonDocument.Parse(SecretRecipeJson.Write(Recipe(which)));

        Assert.Equal(kind, written.RootElement.GetProperty("kind").GetString());
    }

    /// <summary>A plain kind carrying newer settings reads as the plain recipe it names, so a frame can't pass one off as the other.</summary>
    [Fact]
    public void A_plain_kind_ignores_newer_settings_it_carries()
    {
        Assert.True(SecretRecipeJson.TryRead("""{"kind":"characters","length":20,"alphabet":15,"min_digits":5,"symbols":"!"}""", out var read));
        Assert.Equal(SecretRecipe.Default, read);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"kind":"characters","length":20}""")]
    [InlineData("""{"kind":"characters","length":20,"alphabet":31}""")]
    [InlineData("""{"kind":"custom-characters","length":20,"alphabet":15,"min_digits":"five"}""")]
    [InlineData("""{"kind":"custom-characters","length":20,"alphabet":15,"min_digits":40}""")]
    [InlineData("""{"kind":"custom-characters","length":20,"alphabet":15,"symbols":"abc"}""")]
    [InlineData("""{"kind":"words","words":2,"separator":"."}""")]
    [InlineData("""{"kind":"custom-words","words":6,"separator":"7","number":true}""")]
    [InlineData("""{"kind":"pin","length":4}""")]
    public void A_malformed_or_ungeneratable_recipe_is_refused(string json)
    {
        Assert.False(SecretRecipeJson.TryRead(json, out _));
    }

    internal static SecretRecipe Recipe(string which) => which switch
    {
        "custom-characters" => SecretRecipe.For(new PasswordRecipe
        {
            Length = 24,
            Alphabet = PasswordAlphabet.Default,
            ExcludeLookalikes = true,
            SymbolSet = "!@#",
            Excluded = "xyz",
            MinimumDigits = 2,
            MinimumSymbols = 2,
            MaximumRepeating = 2,
            MaximumSequential = 3,
        }),
        "words" => SecretRecipe.For(PassphraseRecipe.Default with { WordCount = 7, Separator = '_' }),
        "custom-words" => SecretRecipe.For(PassphraseRecipe.Default with { Capitalize = true, AddNumber = true }),
        _ => SecretRecipe.Default,
    };
}
