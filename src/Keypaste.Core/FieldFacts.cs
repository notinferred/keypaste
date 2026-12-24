using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography.X509Certificates;

namespace Keypaste.Core;

/// <summary>What identifies a private key without showing it: its kind, such as <c>ED25519</c>, and its SHA256 fingerprint as <c>ssh-keygen -l</c> writes it.</summary>
/// <param name="KeyType">The key's kind, upper-case.</param>
/// <param name="Fingerprint">Such as <c>SHA256:koeAjKq…</c>.</param>
public sealed record PrivateKeyFacts(string KeyType, string Fingerprint);

/// <summary>What a certificate says about itself, for its row's boxed table.</summary>
/// <param name="Subject">Its subject's distinguished name.</param>
/// <param name="Issuer">Its issuer's common name, or its whole name when it has none.</param>
/// <param name="Expires">When it stops being valid.</param>
/// <param name="Names">The DNS names it covers, from its subject alternative names.</param>
/// <param name="IsForTls">Whether it is for a server or client connection, or names no purpose; false for an authority's, which signs others.</param>
public sealed record CertificateFacts(string Subject, string Issuer, DateTimeOffset Expires, IReadOnlyList<string> Names, bool IsForTls);

/// <summary>Reads what identifies a Private key or a Certificate field from its value, so the app can show that instead of the value.</summary>
public static class FieldFacts
{
    private const string _openSshBegin = "-----BEGIN OPENSSH PRIVATE KEY-----";
    private const string _openSshEnd = "-----END OPENSSH PRIVATE KEY-----";
    private static readonly byte[] _openSshMagic = "openssh-key-v1\0"u8.ToArray();

    /// <summary>A private key's kind and fingerprint, read from its public half; an encrypted OpenSSH key's public half is stored in the clear.</summary>
    /// <param name="value">The field's value: an OpenSSH or PKCS#8 PEM private key.</param>
    /// <param name="facts">The facts, when they can be read.</param>
    /// <returns>Whether the value is a key whose public half can be read without its passphrase.</returns>
    public static bool TryReadPrivateKey(string? value, [NotNullWhen(true)] out PrivateKeyFacts? facts)
    {
        facts = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            return TryReadOpenSsh(value, out facts) || TryReadPkcs(value, out facts);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            facts = null;
            return false;
        }
    }

    /// <summary>A PEM certificate's subject, issuer, expiry and names.</summary>
    /// <param name="value">The field's value.</param>
    /// <param name="facts">The facts, when the value is a certificate.</param>
    /// <returns>Whether it is one.</returns>
    public static bool TryReadCertificate(string? value, [NotNullWhen(true)] out CertificateFacts? facts)
    {
        facts = null;

        if (string.IsNullOrWhiteSpace(value) || !value.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var certificate = X509Certificate2.CreateFromPem(value);
            var issuer = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
            List<string> names = [];

            if (certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault() is { } alternative)
            {
                names.AddRange(alternative.EnumerateDnsNames());
            }

            facts = new CertificateFacts(certificate.Subject, issuer.Length > 0 ? issuer : certificate.Issuer, new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero), names, IsForTls(certificate));
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// Only the certificates a value holds, each written again as its own PEM block, so a bundle's private key or anything else beside them
    /// never leaves with them (SECURITY law 4).
    /// </summary>
    /// <param name="value">The field's value, a PEM certificate or a bundle.</param>
    /// <returns>The certificates' PEM, one after another; null when it holds none keypaste can read.</returns>
    public static string? CertificatesOnly(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var written = new StringBuilder();
        var rest = value.AsSpan();

        // Each PEM block by its label: a CERTIFICATE is read and written again on its own; any other, such as a PRIVATE KEY, is skipped.
        while (PemEncoding.TryFind(rest, out var fields))
        {
            if (rest[fields.Label].SequenceEqual("CERTIFICATE"))
            {
                try
                {
                    using var certificate = X509Certificate2.CreateFromPem(rest[fields.Location]);
                    written.Append(certificate.ExportCertificatePem()).Append('\n');
                }
                catch (CryptographicException)
                {
                    return null;
                }
            }

            rest = rest[fields.Location.End..];
        }

        return written.Length == 0 ? null : written.ToString();
    }

    // The purposes a certificate names for itself (RFC 5280, 4.2.1.12): server authentication, client authentication and any.
    private static readonly string[] _tlsPurposes = ["1.3.6.1.5.5.7.3.1", "1.3.6.1.5.5.7.3.2", "2.5.29.37.0"];

    private static bool IsForTls(X509Certificate2 certificate) =>
        !certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(constraints => constraints.CertificateAuthority)
        && certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().All(usage => usage.EnhancedKeyUsages.OfType<Oid>().Any(purpose => _tlsPurposes.Contains(purpose.Value)));

    /// <summary>The days left before a certificate expires, counted in whole days from <paramref name="now"/>; negative once it has.</summary>
    /// <param name="facts">The certificate.</param>
    /// <param name="now">Now.</param>
    /// <returns>The days.</returns>
    public static int DaysLeft(CertificateFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return (int)Math.Floor((facts.Expires - now).TotalDays);
    }

    private static bool TryReadOpenSsh(string value, out PrivateKeyFacts? facts)
    {
        facts = null;

        if (OpenSshPublicKey(value) is not { } publicKey)
        {
            return false;
        }

        var kind = Encoding.ASCII.GetString(new WireReader(publicKey, 0).String());
        facts = new PrivateKeyFacts(KindOf(kind), "SHA256:" + Convert.ToBase64String(SHA256.HashData(publicKey)).TrimEnd('='));
        return true;
    }

    /// <summary>The public half an OpenSSH private key holds in the clear, as SSH writes one, or null when the value is not such a key.</summary>
    internal static byte[]? OpenSshPublicKey(string value)
    {
        var begin = value.IndexOf(_openSshBegin, StringComparison.Ordinal);
        var end = value.IndexOf(_openSshEnd, StringComparison.Ordinal);

        if (begin < 0 || end < begin)
        {
            return null;
        }

        var body = Convert.FromBase64String(string.Concat(value[(begin + _openSshBegin.Length)..end].Where(c => !char.IsWhiteSpace(c))));

        if (!body.AsSpan().StartsWith(_openSshMagic))
        {
            return null;
        }

        var reader = new WireReader(body, _openSshMagic.Length);
        _ = reader.String(); // cipher
        _ = reader.String(); // KDF
        _ = reader.String(); // KDF options

        return reader.UInt32() < 1 ? null : reader.String().ToArray();
    }

    private static bool TryReadPkcs(string value, out PrivateKeyFacts? facts)
    {
        facts = null;

        if (!value.Contains("-----BEGIN ", StringComparison.Ordinal) || !value.Contains("PRIVATE KEY-----", StringComparison.Ordinal)
            || value.Contains("ENCRYPTED PRIVATE KEY", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var make in new Func<AsymmetricAlgorithm>[] { () => RSA.Create(), () => ECDsa.Create() })
        {
            using var key = make();

            try
            {
                key.ImportFromPem(value);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                continue;
            }

            var spki = key.ExportSubjectPublicKeyInfo();
            var kind = key switch
            {
                RSA rsa => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RSA {rsa.KeySize}"),
                ECDsa ec => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ECDSA P-{ec.KeySize}"),
                _ => "KEY",
            };

            facts = new PrivateKeyFacts(kind, "SHA256:" + Convert.ToBase64String(SHA256.HashData(spki)).TrimEnd('='));
            return true;
        }

        return false;
    }

    private static string KindOf(string sshName) => sshName switch
    {
        "ssh-ed25519" => "ED25519",
        "ssh-rsa" => "RSA",
        "ssh-dss" => "DSA",
        _ when sshName.StartsWith("ecdsa-sha2-nistp", StringComparison.Ordinal) => "ECDSA P-" + sshName["ecdsa-sha2-nistp".Length..],
        _ when sshName.StartsWith("sk-", StringComparison.Ordinal) => "SECURITY KEY",
        _ => InvariantUpper.Of(sshName),
    };

    /// <summary>Reads SSH's wire format: big-endian lengths before each string.</summary>
    private ref struct WireReader(ReadOnlySpan<byte> data, int at)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at = at;

        public uint UInt32()
        {
            var value = BinaryPrimitives.ReadUInt32BigEndian(_data[_at..]);
            _at += 4;
            return value;
        }

        public ReadOnlySpan<byte> String()
        {
            var length = checked((int)UInt32());

            if (length < 0 || _at + length > _data.Length)
            {
                throw new FormatException("an SSH string runs past its key");
            }

            var value = _data.Slice(_at, length);
            _at += length;
            return value;
        }
    }
}

/// <summary>What became of <see cref="Vault.SaveCertificate"/>.</summary>
public enum CertificateSaveOutcome
{
    /// <summary>The file holds the certificate, at the path asked for.</summary>
    Saved = 0,

    /// <summary>No entry answers to that name, or it has no Certificate field so named; nothing was written.</summary>
    NotFound = 1,

    /// <summary>Something is already at that path, and it was not touched.</summary>
    PathAlreadyExists = 2,

    /// <summary>The path was reachable and the write still failed; nothing was left at it.</summary>
    Failed = 3,
}
