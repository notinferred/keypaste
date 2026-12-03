using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Sharing;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The share envelope: what it opens with, what it refuses, and that it agrees byte for byte
/// with the vector keypaste.com's tests read.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShareCryptoTests
{
    private const string _secret = "sk_live_51HxTheValueThatMustNotLeak";
    private const string _passphrase = "correct horse battery";

    private static SharePayload Payload(string value = _secret) =>
        new("STRIPE_SECRET_KEY", [new ShareField("password", value)], new DateTimeOffset(2026, 9, 24, 14, 40, 0, TimeSpan.Zero));

    private static SharePayload Open(SealedShare sealedShare, string passphrase = "")
    {
        Assert.True(ShareCrypto.TryOpen(sealedShare.Envelope, sealedShare.Key, passphrase, out var payload, out var error), error);
        return payload;
    }

    private static string Edit(string envelope, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(envelope)!.AsObject();
        change(node);
        return node.ToJsonString();
    }

    private static string Flip(string base64url)
    {
        var bytes = Base64Url.DecodeFromChars(base64url);
        bytes[0] ^= 1;
        return Base64Url.EncodeToString(bytes);
    }

    [Fact]
    public void RoundTrip_NoPassphrase()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), ReadOnlySpan<char>.Empty);

        var payload = Open(sealedShare);

        Assert.False(sealedShare.HasPassphrase);
        Assert.Equal("STRIPE_SECRET_KEY", payload.Title);
        var field = Assert.Single(payload.Fields);
        Assert.Equal("password", field.Name);
        Assert.Equal(_secret, field.Value);
        Assert.Equal(new DateTimeOffset(2026, 9, 24, 14, 40, 0, TimeSpan.Zero), payload.Created);
    }

    [Fact]
    public void RoundTrip_Passphrase()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), _passphrase);

        Assert.True(sealedShare.HasPassphrase);
        Assert.Equal(_secret, Assert.Single(Open(sealedShare, _passphrase).Fields).Value);
    }

    [Fact]
    public void WrongKey_Fails()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), ReadOnlySpan<char>.Empty);

        Assert.False(ShareCrypto.TryOpen(sealedShare.Envelope, Flip(sealedShare.Key), ReadOnlySpan<char>.Empty, out var payload, out _));
        Assert.Null(payload);
    }

    [Fact]
    public void WrongPassphrase_Fails()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), _passphrase);

        Assert.False(ShareCrypto.TryOpen(sealedShare.Envelope, sealedShare.Key, "correct horse battery!", out _, out _));
    }

    [Fact]
    public void LinkKeyAlone_DoesNotOpenAPassphraseShare()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), _passphrase);

        Assert.False(ShareCrypto.TryOpen(sealedShare.Envelope, sealedShare.Key, ReadOnlySpan<char>.Empty, out _, out var error));
        Assert.Contains("passphrase", error, StringComparison.Ordinal);

        // Nor does the key with the passphrase left out of the derivation, the no-passphrase way.
        var stripped = Edit(sealedShare.Envelope, envelope => envelope["kdf"] = null);
        Assert.False(ShareCrypto.TryOpen(stripped, sealedShare.Key, ReadOnlySpan<char>.Empty, out _, out _));
    }

    [Fact]
    public void LoweredIterations_FailAuthentication()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), _passphrase);
        var lowered = Edit(sealedShare.Envelope, envelope => envelope["kdf"]!["iterations"] = 1000);

        Assert.False(ShareCrypto.TryOpen(lowered, sealedShare.Key, _passphrase, out _, out _));
    }

    [Fact]
    public void SwappedSalt_Fails()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), _passphrase);
        var swapped = Edit(sealedShare.Envelope, envelope => envelope["kdf"]!["salt"] = Flip(envelope["kdf"]!["salt"]!.GetValue<string>()));

        Assert.False(ShareCrypto.TryOpen(swapped, sealedShare.Key, _passphrase, out _, out _));
    }

    [Fact]
    public void FlippedCiphertextBit_Fails()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), ReadOnlySpan<char>.Empty);
        var flipped = Edit(sealedShare.Envelope, envelope => envelope["ct"] = Flip(envelope["ct"]!.GetValue<string>()));

        Assert.False(ShareCrypto.TryOpen(flipped, sealedShare.Key, ReadOnlySpan<char>.Empty, out _, out var error));
        Assert.Contains("altered", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TheEnvelopeHoldsNoPlaintextTitleOrValue()
    {
        foreach (var passphrase in new[] { string.Empty, _passphrase })
        {
            var sealedShare = ShareCrypto.Seal(Payload(), passphrase);

            Assert.DoesNotContain(_secret, sealedShare.Envelope, StringComparison.Ordinal);
            Assert.DoesNotContain("STRIPE", sealedShare.Envelope, StringComparison.Ordinal);
            Assert.DoesNotContain("password", sealedShare.Envelope, StringComparison.Ordinal);
            Assert.DoesNotContain(sealedShare.Key, sealedShare.Envelope, StringComparison.Ordinal);
            Assert.DoesNotContain(passphrase.Length == 0 ? "\u0000" : passphrase, sealedShare.Envelope, StringComparison.Ordinal);
            Assert.DoesNotContain(sealedShare.Key, sealedShare.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(_secret, Payload().ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(_secret, Payload().Fields[0].ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EachSealUsesFreshKeyIvAndSalt()
    {
        var first = ShareCrypto.Seal(Payload(), _passphrase);
        var second = ShareCrypto.Seal(Payload(), _passphrase);

        using var a = JsonDocument.Parse(first.Envelope);
        using var b = JsonDocument.Parse(second.Envelope);

        Assert.NotEqual(first.Key, second.Key);
        Assert.Equal(43, first.Key.Length);
        foreach (var name in new[] { "iv", "ct", "check_iv", "check" })
        {
            Assert.NotEqual(a.RootElement.GetProperty(name).GetString(), b.RootElement.GetProperty(name).GetString());
        }

        Assert.NotEqual(
            a.RootElement.GetProperty("kdf").GetProperty("salt").GetString(),
            b.RootElement.GetProperty("kdf").GetProperty("salt").GetString());
        Assert.Equal(ShareCrypto.Pbkdf2Iterations, a.RootElement.GetProperty("kdf").GetProperty("iterations").GetInt32());
    }

    [Fact]
    public void OversizedPayload_IsRefused()
    {
        var big = Payload(new string('x', ShareCrypto.MaximumPlaintextBytes));

        Assert.False(ShareCrypto.Fits(big));
        Assert.Throws<ArgumentException>(() => ShareCrypto.Seal(big, ReadOnlySpan<char>.Empty));
        Assert.True(ShareCrypto.Fits(Payload(new string('x', ShareCrypto.MaximumPlaintextBytes - 200))));
    }

    [Fact]
    public void APassphraseTheViewerCouldNormalizeDifferently_IsRefused()
    {
        Assert.True(ShareCrypto.AcceptsPassphrase("Correct horse, battery! é"));
        Assert.False(ShareCrypto.AcceptsPassphrase("é"));
        Assert.False(ShareCrypto.AcceptsPassphrase("Å"));
        Assert.Throws<ArgumentException>(() => ShareCrypto.Seal(Payload(), "passphrase ✓"));
    }

    [Fact]
    public void CheckVerifiesThePassphraseWithoutTheCiphertext()
    {
        var sealedShare = ShareCrypto.Seal(Payload(), _passphrase);
        var metadata = Edit(sealedShare.Envelope, envelope =>
        {
            envelope.Remove("iv");
            envelope.Remove("ct");
        });

        Assert.True(ShareCrypto.TryCheck(metadata, sealedShare.Key, _passphrase, out var error), error);
        Assert.False(ShareCrypto.TryCheck(metadata, sealedShare.Key, "not the passphrase", out _));
        Assert.False(ShareCrypto.TryCheck(metadata, Flip(sealedShare.Key), _passphrase, out _));
        Assert.False(ShareCrypto.TryOpen(metadata, sealedShare.Key, _passphrase, out _, out _));
    }

    /// <summary>
    /// The vector <c>tests/vectors/share-vector.json</c>, which keypaste.com's tests read too. Version 2 cases, which keypaste
    /// seals now, must seal again to the same bytes; version 1 cases, which 1.0.0 sealed and its links may still hold, must
    /// still open, the password protected and every other field plain.
    /// </summary>
    [Fact]
    public void MatchesTheCrossLanguageVector()
    {
        var path = Path.Combine(VendoredWordList.RepoRoot(), "tests", "vectors", "share-vector.json");
        using var vector = JsonDocument.Parse(File.ReadAllText(path));

        var cases = vector.RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.Equal(4, cases.Count);

        foreach (var sample in cases)
        {
            var version = sample.GetProperty("payload_version").GetInt32();
            var expected = sample.GetProperty("payload");
            var payload = new SharePayload(
                expected.GetProperty("title").GetString()!,
                [.. expected.GetProperty("fields").EnumerateArray().Select(f => new ShareField(
                    f.GetProperty("name").GetString()!,
                    f.GetProperty("value").GetString()!,
                    version == 1 ? f.GetProperty("name").GetString() == "password" : f.GetProperty("protected").GetBoolean()))],
                DateTimeOffset.Parse(expected.GetProperty("created").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
            var passphrase = sample.GetProperty("passphrase").GetString()!;
            var envelope = sample.GetProperty("envelope").GetString()!;
            var key = sample.GetProperty("key").GetString()!;

            if (version == 2)
            {
                var resealed = ShareCrypto.Seal(
                    payload,
                    passphrase,
                    Base64Url.DecodeFromChars(key),
                    Base64Url.DecodeFromChars(sample.GetProperty("iv").GetString()!),
                    Base64Url.DecodeFromChars(sample.GetProperty("check_iv").GetString()!),
                    Base64Url.DecodeFromChars(sample.GetProperty("salt").GetString()!),
                    sample.GetProperty("iterations").GetInt32());

                Assert.Equal(envelope, resealed.Envelope);
                Assert.Equal(key, resealed.Key);
            }

            Assert.True(ShareCrypto.TryOpen(envelope, key, passphrase, out var opened, out var error), error);
            Assert.Equal(payload.Title, opened.Title);
            Assert.Equal(payload.Fields, opened.Fields);
        }
    }

    /// <summary>A payload of 16 KiB, a long note or an RSA key among a typical item's fields, fits; one byte more does not.</summary>
    [Fact]
    public void Sixteen_kibibytes_fit()
    {
        Assert.Equal(16 * 1024, ShareCrypto.MaximumPlaintextBytes);
        var empty = ShareCrypto.Size(new SharePayload("t", [new ShareField("notes", string.Empty)], DateTimeOffset.UnixEpoch));
        var fits = new SharePayload("t", [new ShareField("notes", new string('x', ShareCrypto.MaximumPlaintextBytes - empty))], DateTimeOffset.UnixEpoch);
        var over = new SharePayload("t", [new ShareField("notes", new string('x', ShareCrypto.MaximumPlaintextBytes - empty + 1))], DateTimeOffset.UnixEpoch);

        Assert.True(ShareCrypto.Fits(fits));
        Assert.False(ShareCrypto.Fits(over));

        // The service takes a ciphertext of at most 21867 base64url characters: 16 KiB and the 16-byte tag.
        var sealedShare = ShareCrypto.Seal(fits, ReadOnlySpan<char>.Empty);
        using var envelope = JsonDocument.Parse(sealedShare.Envelope);
        Assert.Equal(21867, envelope.RootElement.GetProperty("ct").GetString()!.Length);
    }
}
