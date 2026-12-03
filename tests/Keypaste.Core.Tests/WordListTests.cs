using System.Security.Cryptography;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The vendored word list, and the pin that makes its entropy claim mean something.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every assertion here reads the vendored file, never <see cref="WordList.Words"/>.</b> The
/// core's own first-use check covers the shipped binary; this covers the repository, and the two
/// have to be independent or the test is asking the code whether the code is right.
/// </para>
/// <para>
/// <b>A digest test alone passes vacuously</b> against an empty or truncated file and a pin
/// regenerated from it, so the digest test also requires the file to hold the literal
/// <see cref="WordList.Count"/> words.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class WordListTests
{
    [Fact]
    public void The_vendored_list_is_the_pinned_one_by_digest_and_size()
    {
        var bytes = File.ReadAllBytes(VendoredWordList.ListPath);

        Assert.Equal(WordList.Digest, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Equal(WordList.Count, VendoredWordList.Words().Length);
    }

    /// <summary>
    /// What the file proves about its words, and nothing more.
    /// </summary>
    /// <remarks>
    /// The character set is asserted rather than assumed because the separator rule is derived
    /// from it: four of these words carry an internal hyphen, which is why a hyphen cannot be a
    /// separator. Prefix-freedom is deliberately <em>not</em> asserted — EFF documents
    /// that for its short list #2, not for this one, and nothing here needs it.
    /// </remarks>
    [Fact]
    public void Every_word_is_three_to_nine_characters_of_lowercase_letters_and_hyphens()
    {
        var words = VendoredWordList.Words();

        Assert.Equal(words.Length, words.Distinct(StringComparer.Ordinal).Count());

        foreach (var word in words)
        {
            Assert.InRange(word.Length, 3, 9);

            foreach (var c in word)
            {
                Assert.True(char.IsAsciiLetterLower(c) || c == '-', $"'{word}' holds '{c}'");
            }
        }
    }

    [Fact]
    public void The_four_hyphenated_words_are_the_reason_a_hyphen_is_not_a_separator()
    {
        Assert.Equal(
            ["drop-down", "felt-tip", "t-shirt", "yo-yo"],
            VendoredWordList.Words()
                .Where(word => word.Contains('-', StringComparison.Ordinal))
                .Order(StringComparer.Ordinal));

        Assert.True(WordList.Contains('-'));
        Assert.False(WordList.Contains('.'));
    }

    /// <summary>
    /// The published per-word entropy figure is derived from the list, not typed beside it.
    /// </summary>
    /// <remarks>
    /// A claim needs something that can hold it. The band alone would pass against a
    /// hard-coded 12.925, so the equality against the file's own count is the half that matters;
    /// the band is what fails if somebody decides <c>BitsPerWord</c> should mean something else.
    /// </remarks>
    [Fact]
    public void The_bits_per_word_figure_comes_from_the_size_of_the_file()
    {
        Assert.Equal(Math.Log2(VendoredWordList.Words().Length), WordList.BitsPerWord);
        Assert.InRange(WordList.BitsPerWord, 12.92, 12.93);
    }

    [Fact]
    public void The_embedded_list_is_the_vendored_list()
    {
        Assert.Equal(VendoredWordList.Words(), WordList.Words.ToArray());
    }
}
