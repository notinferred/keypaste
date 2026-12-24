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

        Assert.True(KeyHalves.TryPrivateKey($"Bag Attributes\n{certificate}\n{key}\nthanks\n", out var taken));
        Assert.Equal(key + "\n", taken);
        Assert.True(KeyHalves.TryPrivateKey(FieldFactsTests.DemoOpenSshKey, out taken));
        Assert.Equal(FieldFactsTests.DemoOpenSshKey + "\n", taken);
        Assert.True(KeyHalves.TryPrivateKey(key.ReplaceLineEndings("\r\n"), out taken));
        Assert.Equal(key.ReplaceLineEndings("\r\n") + "\r\n", taken);
        Assert.True(KeyHalves.TryPrivateKey(ec.ExportEncryptedPkcs8PrivateKeyPem("a passphrase", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)), out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hunter2")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nAAAA")]
    [InlineData("-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n-----BEGIN PRIVATE KEY-----\nBBBB\n-----END PRIVATE KEY-----")]
    public void No_key_half_a_key_or_two_keys_give_none(string? text)
    {
        Assert.False(KeyHalves.TryPrivateKey(text, out var key));
        Assert.Null(key);
    }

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

    private static X509Certificate2 Certificate(CertificateRequest request) => request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
}
