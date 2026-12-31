using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Online;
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
        new("STRIPE_SECRET_KEY", [new ShareField("password", value, FieldType.Secret)], new DateTimeOffset(2026, 9, 24, 14, 40, 0, TimeSpan.Zero));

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

    /// <summary>A character nobody sees seals no new link, since the recipient could not type it again.</summary>
    [Theory]
    [InlineData('\u00a0')]
    [InlineData('\u00ad')]
    [InlineData('\u200b')]
    [InlineData('\t')]
    [InlineData('\u0085')]
    public void A_passphrase_with_a_hidden_character_seals_nothing(char hidden)
    {
        var passphrase = $"a passphrase of{hidden}twenty odd";

        Assert.True(ShareService.IsValidPassphrase(passphrase.Replace(hidden, ' ')));
        Assert.False(ShareCrypto.AcceptsPassphrase(passphrase));
        Assert.False(ShareService.IsValidPassphrase(passphrase));
        Assert.Contains("hidden characters", Assert.Throws<ArgumentException>(() => ShareCrypto.Seal(Payload(), passphrase)).Message, StringComparison.Ordinal);
    }

    /// <summary>A link an earlier keypaste sealed with a no-break space still opens with it.</summary>
    [Fact]
    public void A_link_already_sealed_with_a_hidden_character_still_opens()
    {
        const string envelope = """{"v":1,"alg":"A256GCM","kdf":{"name":"PBKDF2-SHA256","iterations":1,"salt":"AgICAgICAgICAgICAgICAg"},"iv":"AwMDAwMDAwMDAwMD","ct":"iODXqaYLW1H0cJA7ounzYFzimkbodMR6_x8_drRv2PcnkGCRf2xMg1R7c2lvn6i8Z6lBikEdmjrZx_zmcR6tmV5oCyZokps4Vl0Snj6TUxHEGWpmN5Bxbyz5wcWnHPXDDJXcsQqXEB3MtQml0iyRPZ5FXinRy-sY5ailqsnAPk986sMIZg","check_iv":"BAQEBAQEBAQEBAQE","check":"NvmNcEtg96K7oR7cWp3iXA"}""";

        Assert.True(ShareCrypto.TryOpen(envelope, "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE", "old\u00a0link\u00a0passphrase", out var payload, out var error), error);
        Assert.Equal("ada", Assert.Single(payload.Fields).Value);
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
    /// The vector <c>tests/vectors/share-vector.json</c>, which keypaste.com's tests read too. Cases whose fields have types,
    /// as keypaste seals now, must seal again to the same bytes and open with each field's type; those sealed before fields
    /// had types and still held by links that have not expired, must still open, each field typed by <see cref="ShareCrypto.Untyped"/>.
    /// </summary>
    [Fact]
    public void MatchesTheCrossLanguageVector()
    {
        var path = Path.Combine(VendoredWordList.RepoRoot(), "tests", "vectors", "share-vector.json");
        using var vector = JsonDocument.Parse(File.ReadAllText(path));

        var cases = vector.RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.Equal(6, cases.Count);
        Assert.Equal([1, 1, 2, 2, 2, 2], cases.Select(sample => sample.GetProperty("payload_version").GetInt32()));

        foreach (var sample in cases)
        {
            var version = sample.GetProperty("payload_version").GetInt32();
            var expected = sample.GetProperty("payload");
            var created = DateTimeOffset.Parse(expected.GetProperty("created").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            var payload = new SharePayload(expected.GetProperty("title").GetString()!, [.. expected.GetProperty("fields").EnumerateArray().Select(f => Field(version, f))], created);
            var passphrase = sample.GetProperty("passphrase").GetString()!;
            var envelope = sample.GetProperty("envelope").GetString()!;
            var key = sample.GetProperty("key").GetString()!;

            if (expected.GetProperty("fields")[0].TryGetProperty("type", out _))
            {
                var resealed = ShareCrypto.Seal(
                    new SharePayload(payload.Title, [.. expected.GetProperty("fields").EnumerateArray().Select(Sealed)], created),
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

        static FieldType TypeOf(JsonElement field) =>
            FieldTypes.TryParse(field.GetProperty("type").GetString(), out var type) ? type : throw new InvalidDataException("an unknown type in the vector");

        static ShareField Sealed(JsonElement field) => new(field.GetProperty("name").GetString()!, field.GetProperty("value").GetString()!, TypeOf(field));

        static ShareField Field(int version, JsonElement field)
        {
            var name = field.GetProperty("name").GetString()!;
            var value = field.GetProperty("value").GetString()!;

            return version switch
            {
                1 => ShareCrypto.Untyped(name, value, isProtected: name == "password"),
                _ when field.TryGetProperty("type", out _) => ShareCrypto.Declared(name, value, TypeOf(field)),
                _ => ShareCrypto.Untyped(name, value, field.GetProperty("protected").GetBoolean()),
            };
        }
    }

    /// <summary>A type the link declares never loosens what keypaste would keep here: a token declared Text opens as a Secret, and a stricter declared type is kept.</summary>
    [Fact]
    public void A_declared_type_opens_no_looser_than_keypastes_own()
    {
        var sealedShare = ShareCrypto.Seal(
            new SharePayload(
                "t",
                [
                    new ShareField("API", "sk-proj-0123456789abcdefghij", FieldType.Text),
                    new ShareField("password", "p", FieldType.Text),
                    new ShareField("GITHUB_2FA", "JBSWY3DPEHPK3PXP", FieldType.Text),
                    new ShareField("Renews", "2027-01-31", FieldType.Date),
                    new ShareField("Region", "us-east-1", FieldType.Note),
                ],
                DateTimeOffset.UnixEpoch),
            string.Empty);

        Assert.True(ShareCrypto.TryOpen(sealedShare.Envelope, sealedShare.Key, string.Empty, out var opened, out var error), error);
        Assert.Equal(
            [FieldType.Secret, FieldType.Secret, FieldType.OneTimeCode, FieldType.Date, FieldType.Note],
            opened.Fields.Select(field => field.Type));
    }

    /// <summary>A received field is masked unless its type is one a person can be shown, so a one-time code's setup key never shows in the clear.</summary>
    [Theory]
    [InlineData(FieldType.Text, false)]
    [InlineData(FieldType.Url, false)]
    [InlineData(FieldType.Email, false)]
    [InlineData(FieldType.Date, false)]
    [InlineData(FieldType.Checkbox, false)]
    [InlineData(FieldType.Secret, true)]
    [InlineData(FieldType.OneTimeCode, true)]
    [InlineData(FieldType.Passkey, true)]
    [InlineData(FieldType.File, true)]
    [InlineData(FieldType.Reference, true)]
    public void A_received_field_is_masked_unless_a_person_can_be_shown_its_type(FieldType type, bool masked) =>
        Assert.Equal(masked, new ShareField("F", "v", type).Masked);

    /// <summary>A link that declares a Reference keeps it only for a whole reference; a plain value is guessed, so a sender can't mislabel a secret.</summary>
    [Fact]
    public void A_declared_reference_holds_only_for_a_whole_reference()
    {
        Assert.Equal(FieldType.Reference, ShareCrypto.Declared("LINK", "{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}", FieldType.Reference).Type);
        Assert.Equal(FieldType.Secret, ShareCrypto.Declared("LINK", "sk-live-1", FieldType.Reference).Type);
    }

    /// <summary>keypaste 1.0.2 takes payload version 2 alone, reads each field's name, value and whether it is protected, and masks a protected one; it never shows what this version masks.</summary>
    [Fact]
    public void A_link_of_every_type_reads_in_keypaste_102_with_everything_masked_here_protected()
    {
        List<ShareField> fields = [.. FieldTypes.All.Select(each => new ShareField(each.Token, $"value of {each.Token}", each.Type))];
        var sealedShare = ShareCrypto.Seal(new SharePayload("t", fields, DateTimeOffset.UnixEpoch), string.Empty);

        using var envelope = JsonDocument.Parse(sealedShare.Envelope);
        var sealedBytes = Base64Url.DecodeFromChars(envelope.RootElement.GetProperty("ct").GetString()!);
        var plaintext = new byte[sealedBytes.Length - ShareCrypto.TagBytes];
        using (var aes = new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, Base64Url.DecodeFromChars(sealedShare.Key), 32, info: Encoding.UTF8.GetBytes("keypaste share v1")), ShareCrypto.TagBytes))
        {
            aes.Decrypt(Base64Url.DecodeFromChars(envelope.RootElement.GetProperty("iv").GetString()!), sealedBytes.AsSpan(0, plaintext.Length), sealedBytes.AsSpan(plaintext.Length), plaintext, Encoding.UTF8.GetBytes("keypaste-share:v1:none"));
        }

        using var payload = JsonDocument.Parse(plaintext);
        Assert.Equal(2, payload.RootElement.GetProperty("v").GetInt32());
        Assert.Equal(
            fields.Select(field => (field.Name, field.Value, field.Masked)),
            payload.RootElement.GetProperty("fields").EnumerateArray().Select(field => (field.GetProperty("name").GetString()!, field.GetProperty("value").GetString()!, field.GetProperty("protected").GetBoolean())));
    }

    /// <summary>A link sealed before fields had types opens with each guessed safe-first: the standard fields fixed, a protected custom field a secret, a plain one by its shape.</summary>
    [Fact]
    public void A_link_without_types_opens_with_its_fields_guessed_safe_first()
    {
        var path = Path.Combine(VendoredWordList.RepoRoot(), "tests", "vectors", "share-vector.json");
        using var vector = JsonDocument.Parse(File.ReadAllText(path));
        var sample = vector.RootElement.GetProperty("cases").EnumerateArray().First(each => each.GetProperty("payload_version").GetInt32() == 2);

        Assert.True(ShareCrypto.TryOpen(sample.GetProperty("envelope").GetString()!, sample.GetProperty("key").GetString()!, string.Empty, out var opened, out var error), error);
        Assert.Equal(
            [("username", FieldType.Text), ("password", FieldType.Secret), ("Recovery codes", FieldType.Secret)],
            opened.Fields.Select(field => (field.Name, field.Type)));
    }

    /// <summary>A payload of 16 KiB, a long note or an RSA key among a typical item's fields, fits; one byte more does not.</summary>
    [Fact]
    public void Sixteen_kibibytes_fit()
    {
        Assert.Equal(16 * 1024, ShareCrypto.MaximumPlaintextBytes);
        var empty = ShareCrypto.Size(new SharePayload("t", [new ShareField("notes", string.Empty, FieldType.Note)], DateTimeOffset.UnixEpoch));
        var fits = new SharePayload("t", [new ShareField("notes", new string('x', ShareCrypto.MaximumPlaintextBytes - empty), FieldType.Note)], DateTimeOffset.UnixEpoch);
        var over = new SharePayload("t", [new ShareField("notes", new string('x', ShareCrypto.MaximumPlaintextBytes - empty + 1), FieldType.Note)], DateTimeOffset.UnixEpoch);

        Assert.True(ShareCrypto.Fits(fits));
        Assert.False(ShareCrypto.Fits(over));

        // The service takes a ciphertext of at most 21867 base64url characters: 16 KiB and the 16-byte tag.
        var sealedShare = ShareCrypto.Seal(fits, ReadOnlySpan<char>.Empty);
        using var envelope = JsonDocument.Parse(sealedShare.Envelope);
        Assert.Equal(21867, envelope.RootElement.GetProperty("ct").GetString()!.Length);
    }
}
