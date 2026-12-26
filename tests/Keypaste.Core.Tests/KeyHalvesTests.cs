using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What is taken from a pasted text or a chosen file: one private key or the certificates, never the rest; and whether two halves belong together.</summary>
[Trait("Level", "Unit")]
public sealed class KeyHalvesTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-key-halves-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Only_the_key_is_taken_from_a_text_that_holds_more()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = ec.ExportPkcs8PrivateKeyPem();
        var certificate = FieldFactsTests.DemoCertificate("a.acme.dev", DateTimeOffset.UtcNow.AddDays(30), "a.acme.dev");

        Assert.True(KeyHalves.TryPrivateKey($"Bag Attributes\n{certificate}\n{key}\nthanks\n", out var taken, out _));
        Assert.Equal(key + "\n", taken);
        Assert.True(KeyHalves.TryPrivateKey(FieldFactsTests.DemoOpenSshKey, out taken, out _));
        Assert.Equal(FieldFactsTests.DemoOpenSshKey + "\n", taken);
        Assert.True(KeyHalves.TryPrivateKey(key.ReplaceLineEndings("\r\n"), out taken, out _));
        Assert.Equal(key.ReplaceLineEndings("\r\n") + "\r\n", taken);
        Assert.True(KeyHalves.TryPrivateKey(ec.ExportEncryptedPkcs8PrivateKeyPem("a passphrase", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)), out _, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hunter2")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nAAAA")]
    [InlineData("-----BEGIN PRIVATE KEY-----END PRIVATE KEY-----")]
    [InlineData("-----BEGIN PRIVATE KEY----------END PRIVATE KEY-----")]
    [InlineData("-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n-----BEGIN PRIVATE KEY-----\nBBBB\n-----END PRIVATE KEY-----")]
    public void No_key_half_a_key_or_two_keys_give_none(string? text)
    {
        Assert.False(KeyHalves.TryPrivateKey(text, out var key, out _));
        Assert.Null(key);
    }

    /// <summary>Each kind keeps its lines as they are written, whichever system wrote them and whatever stands around them.</summary>
    [Theory]
    [MemberData(nameof(DemoKeys.AllKinds), MemberType = typeof(DemoKeys))]
    public void A_whole_key_of_every_kind_is_taken(string kind)
    {
        var key = DemoKeys.Pem(kind);
        Assert.True(KeyHalves.TryPrivateKey(key, out var taken, out _));
        Assert.Equal(key + "\n", taken);
        Assert.True(KeyHalves.TryPrivateKey(key.ReplaceLineEndings("\r\n"), out taken, out _));
        Assert.Equal(key.ReplaceLineEndings("\r\n") + "\r\n", taken);
        Assert.True(KeyHalves.TryPrivateKey($" \t\n  {key}  \n ", out taken, out _));
        Assert.Equal(key + "\n", taken);
        Assert.True(KeyHalves.TryPrivateKey($"{key}\n", out taken, out _));
        Assert.Equal(key + "\n", taken);
    }

    /// <summary>Spaces around a line never belong to a key, and ssh-keygen and OpenSSL refuse one that has them.</summary>
    [Theory]
    [MemberData(nameof(DemoKeys.AllKinds), MemberType = typeof(DemoKeys))]
    public void Spaces_around_a_key_s_lines_are_left_out(string kind)
    {
        var key = DemoKeys.Pem(kind);

        foreach (var spaced in new[] { "    " + key.Replace("\n", "\n    ", StringComparison.Ordinal), key.Replace("\n", " \t\n", StringComparison.Ordinal), $"key: |\n\t{key.Replace("\n", "  \n\t", StringComparison.Ordinal)}  \n" })
        {
            Assert.True(KeyHalves.TryPrivateKey(spaced, out var taken, out _));
            Assert.Equal(key + "\n", taken);
            Assert.True(KeyHalves.TryPrivateKey(spaced.ReplaceLineEndings("\r\n"), out taken, out _));
            Assert.Equal(key.ReplaceLineEndings("\r\n") + "\r\n", taken);
        }
    }

    /// <summary>Keys ssh-keygen made, one with a passphrase and OpenSSL's older header lines: indented it refuses each, and what is taken it opens.</summary>
    [Theory]
    [InlineData("ed25519", "RFC4716", "")]
    [InlineData("rsa", "PEM", "")]
    [InlineData("rsa", "PEM", "a passphrase")]
    public void Ssh_keygen_opens_what_is_taken_of_an_indented_key(string type, string format, string passphrase)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "ssh-keygen reads a key by a Unix path");
        Assert.SkipUnless(File.Exists("/usr/bin/ssh-keygen"), "ssh-keygen is not installed");

        var path = Path.Combine(_directory, "made");
        Assert.True(ServedFilesTests.Ran("/usr/bin/ssh-keygen", ["-q", "-t", type, "-m", format, "-N", passphrase, "-C", string.Empty, "-f", path]).Succeeded);
        var key = File.ReadAllText(path);
        var opened = ServedFilesTests.Ran("/usr/bin/ssh-keygen", ["-y", "-P", passphrase, "-f", path]);
        Assert.True(opened.Succeeded);
        Assert.Equal(passphrase.Length > 0, key.Contains("Proc-Type: 4,ENCRYPTED", StringComparison.Ordinal));
        var indented = "  " + key.Replace("\n", "\n  ", StringComparison.Ordinal);

        File.WriteAllText(path, indented);
        Assert.False(ServedFilesTests.Ran("/usr/bin/ssh-keygen", ["-y", "-P", passphrase, "-f", path]).Succeeded);

        Assert.True(KeyHalves.TryPrivateKey(indented, out var taken, out _));
        File.WriteAllText(path, taken);
        Assert.Equal(opened, ServedFilesTests.Ran("/usr/bin/ssh-keygen", ["-y", "-P", passphrase, "-f", path]));
    }

    [Theory]
    [MemberData(nameof(DemoKeys.AllKinds), MemberType = typeof(DemoKeys))]
    public void A_key_cut_short_is_not_taken(string kind)
    {
        var key = DemoKeys.Pem(kind);
        var lines = key.Split('\n');

        foreach (var cut in new[] { 1, 4, 8 })
        {
            Refused($"{key[..key.LastIndexOf('\n')].TrimEnd('=')[..^cut]}\n{lines[^1]}");
        }

        Refused(string.Join('\n', lines[..^1]));
        Refused(string.Join('\n', [lines[0], lines[^1]]));

        // An older encrypted key says nothing of its length, so a whole line gone from it can't be told.
        if (kind != DemoKeys.LockedByOpenSsl && lines.Length > 4)
        {
            Refused(string.Join('\n', [.. lines[..^3], .. lines[^2..]]));
        }
    }

    [Theory]
    [MemberData(nameof(DemoKeys.AllKinds), MemberType = typeof(DemoKeys))]
    public void A_key_without_its_line_breaks_is_told_apart_and_not_taken(string kind)
    {
        var key = DemoKeys.Pem(kind);

        foreach (var written in new[] { key.Replace("\n", "\\n", StringComparison.Ordinal), key.Replace("\n", "\\r\\n", StringComparison.Ordinal), key.Replace("\n", " ", StringComparison.Ordinal), $"{{\"private_key\": \"{key.Replace("\n", "\\n", StringComparison.Ordinal)}\\n\"}}" })
        {
            Assert.False(KeyHalves.TryPrivateKey(written, out var taken, out var refusal));
            Assert.Null(taken);
            Assert.Equal(PrivateKeyRefusal.LacksLineBreaks, refusal);
        }
    }

    /// <summary>Every character of the key is changed in turn. Only a change inside bytes nothing can check without a passphrase, in an Ed25519 key's own secret, or in a version that may be either, goes unseen.</summary>
    [Theory]
    [MemberData(nameof(DemoKeys.Kinds), MemberType = typeof(DemoKeys))]
    public void A_changed_character_is_seen_wherever_it_can_be(string kind)
    {
        var key = DemoKeys.Pem(kind);
        var from = key.LastIndexOf("\n\n", StringComparison.Ordinal) is > 0 and var gap ? gap : key.IndexOf('\n', StringComparison.Ordinal);
        var to = key.LastIndexOf('\n');
        var whole = Convert.FromBase64String(key[from..to]);
        var unseen = DemoKeys.Unseen(kind, whole);

        for (var at = from; at < to; at++)
        {
            if (key[at] is '\n' or '=')
            {
                continue;
            }

            var changed = $"{key[..at]}{(key[at] == 'A' ? 'B' : 'A')}{key[(at + 1)..]}";
            var held = new byte[whole.Length];
            var isRead = Convert.TryFromBase64String(changed[from..to], held, out _);
            var differs = Enumerable.Range(0, whole.Length).Where(index => held[index] != whole[index]).ToList();

            if (!isRead || differs.Exists(index => !unseen.Contains(index)))
            {
                Assert.False(KeyHalves.TryPrivateKey(changed, out _, out _), $"a changed character {at} was taken");
            }
        }
    }

    [Theory]
    [InlineData("PRIVATE KEY", "hello, this is not a key!")]
    [InlineData("PRIVATE KEY", "aGVsbG8sIHRoaXMgaXMgbm90IGEga2V5IQ==")]
    [InlineData("OPENSSH PRIVATE KEY", "aGVsbG8sIHRoaXMgaXMgbm90IGEga2V5IQ==")]
    [InlineData("RSA PRIVATE KEY", "")]
    public void What_only_has_a_key_s_first_and_last_line_is_not_taken(string label, string body) =>
        Refused($"-----BEGIN {label}-----\n{body}\n-----END {label}-----");

    [Fact]
    public void A_kind_keypaste_does_not_know_is_told_apart_from_a_broken_key()
    {
        foreach (var text in new[] { DemoKeys.OfUnknownKind, "-----BEGIN OTHER PRIVATE KEY-----\nAAAA\n-----END OTHER PRIVATE KEY-----" })
        {
            Assert.False(KeyHalves.TryPrivateKey(text, out _, out var refusal));
            Assert.Equal(PrivateKeyRefusal.UnknownKind, refusal);
        }
    }

    [Fact]
    public void A_key_under_another_kind_s_name_is_not_taken() =>
        Refused(DemoKeys.Pem("RSA").Replace("RSA PRIVATE", "EC PRIVATE", StringComparison.Ordinal));

    [Fact]
    public void A_certificate_is_taken_from_a_text_or_a_binary_file_without_a_key_beside_it()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Certificate(new CertificateRequest("CN=a.acme.dev", ec, HashAlgorithmName.SHA256));
        var pem = certificate.ExportCertificatePem();

        var bundle = KeyHalves.CertificatesOf(Encoding.UTF8.GetBytes($"{pem}\n{ec.ExportPkcs8PrivateKeyPem()}\n"), out var heldKey);
        Assert.True(heldKey);
        Assert.DoesNotContain("PRIVATE KEY", bundle, StringComparison.Ordinal);
        Assert.True(FieldFacts.TryReadCertificate(bundle, out _));

        Assert.Equal(pem + "\n", KeyHalves.CertificatesOf(certificate.RawData, out heldKey));
        Assert.False(heldKey);

        Assert.Equal(pem + "\n", KeyHalves.CertificatesOf(Encoding.UTF8.GetBytes($"  {pem.Replace("\n", " \n  ", StringComparison.Ordinal)}\n"), out _));
        Assert.Null(KeyHalves.CertificatesOf("hunter2"u8, out _));
        Assert.Null(KeyHalves.CertificatesOf([0, 1, 2, 255], out _));
    }

    [Fact]
    public void A_key_fits_its_own_certificate_and_public_key_and_no_others()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var rsa = RSA.Create(2048);
        using var ofEc = Certificate(new CertificateRequest("CN=ec", ec, HashAlgorithmName.SHA256));
        using var ofRsa = Certificate(new CertificateRequest("CN=rsa", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        foreach (var ecKey in new[] { ec.ExportPkcs8PrivateKeyPem(), ec.ExportECPrivateKeyPem() })
        {
            Assert.True(KeyHalves.Match(ecKey, ofEc.ExportCertificatePem()));
            Assert.True(KeyHalves.Match(ecKey, ec.ExportSubjectPublicKeyInfoPem()));
            Assert.False(KeyHalves.Match(ecKey, ofRsa.ExportCertificatePem()));
        }

        foreach (var rsaKey in new[] { rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportRSAPrivateKeyPem() })
        {
            Assert.True(KeyHalves.Match(rsaKey, ofRsa.ExportCertificatePem()));
            Assert.True(KeyHalves.Match(rsaKey, rsa.ExportSubjectPublicKeyInfoPem()));
            Assert.False(KeyHalves.Match(rsaKey, ofEc.ExportCertificatePem()));
        }

        Assert.True(KeyHalves.Match(ec.ExportPkcs8PrivateKeyPem(), ofRsa.ExportCertificatePem() + "\n" + ofEc.ExportCertificatePem()));
        Assert.False(KeyHalves.Match(ec.ExportPkcs8PrivateKeyPem(), ofRsa.ExportCertificatePem() + "\n" + ofRsa.ExportCertificatePem()));

        Assert.True(FieldFacts.TryReadPrivateKey(ec.ExportPkcs8PrivateKeyPem(), out var facts));
        Assert.True(KeyHalves.Match(ec.ExportPkcs8PrivateKeyPem(), facts.Fingerprint));
        Assert.False(KeyHalves.Match(rsa.ExportPkcs8PrivateKeyPem(), facts.Fingerprint));
    }

    /// <summary>The public line and the fingerprint are what ssh-keygen gives for the demo key.</summary>
    [Fact]
    public void An_openssh_key_fits_the_public_line_and_fingerprint_ssh_keygen_gives()
    {
        const string line = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIEA91H8iBp703/MA0t81cLho6hXn/+G9AgXNeSk+YAsT deploy@acme";
        const string other = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIEB91H8iBp703/MA0t81cLho6hXn/+G9AgXNeSk+YAsT deploy@acme";

        Assert.True(KeyHalves.Match(FieldFactsTests.DemoOpenSshKey, line));
        Assert.False(KeyHalves.Match(FieldFactsTests.DemoOpenSshKey, other));
        Assert.True(KeyHalves.Match(FieldFactsTests.DemoOpenSshKey, "SHA256:koeAjKqLBqXOX+tpPSqA1Qy/eOBcrCU6pk3FR8QbJvY"));
        Assert.False(KeyHalves.Match(FieldFactsTests.DemoOpenSshKey, "SHA256:aoeAjKqLBqXOX+tpPSqA1Qy/eOBcrCU6pk3FR8QbJvY"));
    }

    [Fact]
    public void What_cannot_be_read_is_told_apart_from_what_does_not_fit()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Certificate(new CertificateRequest("CN=a", ec, HashAlgorithmName.SHA256));
        var locked = ec.ExportEncryptedPkcs8PrivateKeyPem("a passphrase", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));

        Assert.Null(KeyHalves.Match(locked, certificate.ExportCertificatePem()));
        Assert.Null(KeyHalves.Match(ec.ExportPkcs8PrivateKeyPem(), "not a key"));
        Assert.Null(KeyHalves.Match(ec.ExportPkcs8PrivateKeyPem(), null));
        Assert.Null(KeyHalves.Match(string.Empty, certificate.ExportCertificatePem()));
    }

    [Fact]
    public void A_file_is_read_whole_or_refused_without_naming_it()
    {
        var path = Path.Combine(_directory, "id_deploy");
        File.WriteAllText(path, "a key");
        Assert.Equal("a key"u8.ToArray(), KeyFile.Read(path, out var failure));
        Assert.Empty(failure);

        File.WriteAllBytes(path, new byte[KeyFile.MaximumSize + 1]);
        Assert.Null(KeyFile.Read(path, out failure));
        Assert.Equal("That file is too large to be a key or a certificate.", failure);

        File.WriteAllBytes(path, []);

        foreach (var refused in new[] { path, _directory, Path.Combine(_directory, "missing") })
        {
            Assert.Null(KeyFile.Read(refused, out failure));
            Assert.NotEmpty(failure);
            Assert.DoesNotContain(Path.GetFileName(refused), failure, StringComparison.Ordinal);
        }
    }

    private static void Refused(string text)
    {
        Assert.False(KeyHalves.TryPrivateKey(text, out var key, out var refusal));
        Assert.Null(key);
        Assert.Equal(PrivateKeyRefusal.NotOneWholeKey, refusal);
    }

    private static X509Certificate2 Certificate(CertificateRequest request) => request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
}
