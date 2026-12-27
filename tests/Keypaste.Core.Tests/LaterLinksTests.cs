using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A share link a later keypaste made is told apart from one that is none, before it is opened where the link itself shows it.</summary>
[Trait("Level", "Unit")]
public sealed class LaterLinksTests
{
    /// <summary>A later version that changes what a link holds can say so in the link, which this one refuses before it asks the service.</summary>
    [Fact]
    public void A_link_with_a_part_this_version_does_not_know_is_refused_before_it_is_opened()
    {
        var link = $"https://share.keypaste.com/#{new string('A', 22)}.{new string('A', 43)}";
        Assert.True(ShareAddress.TryRead(link, out _));
        Assert.False(ShareAddress.TryRead(link + ".3", out _));
        Assert.True(ShareAddress.IsNewer(link + ".3"));
    }

    [Theory]
    [InlineData(".3", true)]
    [InlineData(".3.more_parts-here", true)]
    [InlineData("AAAA", true)]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("...", false)]
    [InlineData(".3?", false)]
    [InlineData(").", false)]
    public void Only_a_link_that_goes_on_is_a_later_ones(string more, bool isNewer)
    {
        var link = $"https://share.keypaste.com/#{new string('A', 22)}.{new string('A', 43)}{more}";
        Assert.Equal(isNewer, ShareAddress.IsNewer(link));

        var handed = "keypaste://share?link=" + Uri.EscapeDataString(link);
        Assert.Equal(isNewer, ShareAddress.IsNewer(handed));
        Assert.Equal(isNewer || more.Length == 0, HandedLink.TryParse(handed, out _));
    }

    /// <summary>A link of today's shape whose content only a later version reads: the view is used by then, so what is said is what to do next.</summary>
    [Theory]
    [InlineData(1, 3, 2)]
    [InlineData(1, 3, 0)]
    [InlineData(2, 2, 1)]
    public void A_share_only_a_later_version_reads_says_to_update(int envelope, int payload, int left)
    {
        var key = new byte[32];
        var opened = ShareOpener.Unseal(new ShareHeld(Sealed(key, envelope, $"{payload}"), Base64Url.EncodeToString(key), left, null, null), []);

        Assert.Equal((ShareOpenEnd.Failed, true, ShareViewSpent.Yes), (opened.End, opened.NeedsUpdate, opened.Spent));
        Assert.Null(opened.Payload);
        Assert.StartsWith("this link was made by a newer keypaste", opened.Message, StringComparison.Ordinal);
        Assert.Contains("update keypaste", opened.Message, StringComparison.Ordinal);
        Assert.Equal(left == 0, opened.Message.Contains("ask its sender for a new link", StringComparison.Ordinal));
    }

    /// <summary>A version written as anything but a number is no later one's, and what is said is what any share that can't be read says.</summary>
    [Theory]
    [InlineData("\"3\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("[3]")]
    [InlineData("{}")]
    [InlineData("1.5")]
    public void A_share_whose_version_is_no_number_ends_in_the_ordinary_answer(string payload)
    {
        var key = new byte[32];
        var opened = ShareOpener.Unseal(new ShareHeld(Sealed(key, 1, payload), Base64Url.EncodeToString(key), 1, null, null), []);

        Assert.Equal((ShareOpenEnd.Failed, false, ShareViewSpent.Yes), (opened.End, opened.NeedsUpdate, opened.Spent));
        Assert.EndsWith("opening it used one of its views", opened.Message, StringComparison.Ordinal);
    }

    /// <summary>What an ordinary share holds under another version number, sealed as keypaste seals one.</summary>
    private static string Sealed(byte[] key, int envelope, string payload)
    {
        var plain = Encoding.UTF8.GetBytes($$"""{"v":{{payload}},"title":"t","fields":[],"created":"2026-12-01T00:00:00Z","later":1}""");
        var content = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: Encoding.UTF8.GetBytes("keypaste share v1"));
        var (iv, checkIv, held, check) = (new byte[12], new byte[12], new byte[plain.Length + 16], new byte[16]);
        checkIv[0] = 1;
        using AesGcm aes = new(content, 16);
        aes.Encrypt(iv, plain, held.AsSpan(0, plain.Length), held.AsSpan(plain.Length), Encoding.UTF8.GetBytes("keypaste-share:v1:none"));
        aes.Encrypt(checkIv, Array.Empty<byte>(), Array.Empty<byte>(), check, Encoding.UTF8.GetBytes("keypaste-share-check:v1"));
        return $$"""{"v":{{envelope}},"alg":"A256GCM","kdf":null,"iv":"{{Base64Url.EncodeToString(iv)}}","ct":"{{Base64Url.EncodeToString(held)}}","check_iv":"{{Base64Url.EncodeToString(checkIv)}}","check":"{{Base64Url.EncodeToString(check)}}"}""";
    }
}
