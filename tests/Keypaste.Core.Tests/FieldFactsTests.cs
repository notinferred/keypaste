using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Keypaste.Core.Tests;

[Trait("Level", "Unit")]
public sealed class FieldFactsTests
{
    /// <summary>A demo key made for these tests, never used anywhere; ssh-keygen -l gives its fingerprint as below.</summary>
    internal const string DemoOpenSshKey = """
        -----BEGIN OPENSSH PRIVATE KEY-----
        b3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAABAAAAMwAAAAtzc2gtZW
        QyNTUxOQAAACBAPdR/Igae9N/zANLfNXC4aOoV5//hvQIFzXkpPmALEwAAAJBoA/rSaAP6
        0gAAAAtzc2gtZWQyNTUxOQAAACBAPdR/Igae9N/zANLfNXC4aOoV5//hvQIFzXkpPmALEw
        AAAEA7yXA6HjFLgw/IeBaSSKfmrCh434khLHzyA4PwNW0p1UA91H8iBp703/MA0t81cLho
        6hXn/+G9AgXNeSk+YAsTAAAAC2RlcGxveUBhY21lAQI=
        -----END OPENSSH PRIVATE KEY-----
        """;

    [Fact]
    public void An_openssh_key_gives_its_kind_and_the_fingerprint_ssh_keygen_gives()
    {
        Assert.True(FieldFacts.TryReadPrivateKey(DemoOpenSshKey, out var facts));
        Assert.Equal("ED25519", facts.KeyType);
        Assert.Equal("SHA256:koeAjKqLBqXOX+tpPSqA1Qy/eOBcrCU6pk3FR8QbJvY", facts.Fingerprint);
    }

    [Fact]
    public void A_pkcs8_key_gives_its_kind_and_a_fingerprint()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.True(FieldFacts.TryReadPrivateKey(key.ExportPkcs8PrivateKeyPem(), out var facts));
        Assert.Equal("ECDSA P-256", facts.KeyType);
        Assert.StartsWith("SHA256:", facts.Fingerprint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a key")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\n-----END OPENSSH PRIVATE KEY-----")]
    public void Anything_else_gives_nothing(string value) => Assert.False(FieldFacts.TryReadPrivateKey(value, out _));

    [Fact]
    public void A_certificate_gives_its_subject_issuer_expiry_and_names()
    {
        var expires = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var pem = DemoCertificate("api.acme.dev", expires, "api.acme.dev", "acme.dev");

        Assert.True(FieldFacts.TryReadCertificate(pem, out var facts));
        Assert.Equal("CN=api.acme.dev", facts.Subject);
        Assert.Equal("api.acme.dev", facts.Issuer);
        Assert.Equal(expires, facts.Expires);
        Assert.Equal(["api.acme.dev", "acme.dev"], facts.Names);
        Assert.Equal(20, FieldFacts.DaysLeft(facts, expires.AddDays(-20)));
        Assert.False(FieldFacts.TryReadCertificate("not a certificate", out _));
    }

    /// <summary>Only a certificate for a server or client connection, or one that names no purpose, is a TLS one; an authority's signs others, whatever purpose it names.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, false, "1.3.6.1.5.5.7.3.1")]
    [InlineData(true, false, "1.3.6.1.5.5.7.3.2")]
    [InlineData(true, false, "2.5.29.37.0")]
    [InlineData(true, false, "1.3.6.1.5.5.7.3.4", "1.3.6.1.5.5.7.3.1")]
    [InlineData(false, false, "1.3.6.1.5.5.7.3.3")]
    [InlineData(false, false, "1.3.6.1.5.5.7.3.4")]
    [InlineData(false, true)]
    [InlineData(false, true, "1.3.6.1.5.5.7.3.1", "1.3.6.1.5.5.7.3.2")]
    public void A_certificate_says_whether_it_is_for_TLS(bool expected, bool isAuthority, params string[] purposes)
    {
        Assert.True(FieldFacts.TryReadCertificate(CertificateFor(isAuthority, purposes), out var facts));
        Assert.Equal(expected, facts.IsForTls);
    }

    /// <summary>A self-signed certificate naming <paramref name="purposes"/>, or an authority's.</summary>
    internal static string CertificateFor(bool isAuthority, params string[] purposes)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=acme", key, HashAlgorithmName.SHA256);

        if (isAuthority)
        {
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        }

        if (purposes.Length > 0)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([.. purposes.Select(purpose => new Oid(purpose))], critical: false));
        }

        using var certificate = request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero));
        return certificate.ExportCertificatePem();
    }

    [Fact]
    public void A_bundle_gives_its_certificates_alone_never_its_private_key()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var first = DemoCertificate("a.acme.dev", DateTimeOffset.UtcNow.AddDays(30), "a.acme.dev");
        var second = DemoCertificate("b.acme.dev", DateTimeOffset.UtcNow.AddDays(30), "b.acme.dev");
        var bundle = $"{first}\n{key.ExportPkcs8PrivateKeyPem()}\n{second}\n";

        var certificates = FieldFacts.CertificatesOnly(bundle)!;

        Assert.Equal(2, certificates.Split("BEGIN CERTIFICATE").Length - 1);
        Assert.DoesNotContain("PRIVATE KEY", certificates, StringComparison.Ordinal);
        Assert.Null(FieldFacts.CertificatesOnly(key.ExportPkcs8PrivateKeyPem()));
    }

    /// <summary>A self-signed certificate's PEM, for screens and tests.</summary>
    internal static string DemoCertificate(string subject, DateTimeOffset expires, params string[] names)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={subject}", key, HashAlgorithmName.SHA256);
        var alternative = new SubjectAlternativeNameBuilder();

        foreach (var name in names)
        {
            alternative.AddDnsName(name);
        }

        request.CertificateExtensions.Add(alternative.Build());
        using var certificate = request.CreateSelfSigned(expires.AddYears(-1), expires);
        return certificate.ExportCertificatePem();
    }
}
