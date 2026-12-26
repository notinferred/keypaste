using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography.X509Certificates;

namespace Keypaste.Core;

/// <summary>Why no private key was taken from a text.</summary>
public enum PrivateKeyRefusal
{
    /// <summary>One was taken.</summary>
    None = 0,

    /// <summary>The text holds no private key, several, or one that is cut short or damaged.</summary>
    NotOneWholeKey = 1,

    /// <summary>It holds one whose lines run together or whose line breaks are written as <c>\n</c>, which no program reads as a key.</summary>
    LacksLineBreaks = 2,

    /// <summary>It holds one of a kind keypaste doesn't know, so whether it is whole can't be told.</summary>
    UnknownKind = 3,
}

/// <summary>What a pasted text or a file holds of a key or a certificate, and whether two of them belong together.</summary>
public static class KeyHalves
{
    private const string _begin = "-----BEGIN ";
    private const string _dashes = "-----";
    private const string _privateKey = "PRIVATE KEY";

    /// <summary>
    /// Only the private key a text holds, without a certificate or anything else beside it. Its lines stay as they are written, but for
    /// the spaces around them, which other programs refuse. It is taken only when what it holds is what its first line names
    /// (<see cref="WholeKey"/>); one that asks for a passphrase counts.
    /// </summary>
    /// <param name="value">The text.</param>
    /// <param name="key">The key's PEM block, ending in one line end.</param>
    /// <param name="refusal">Why none was taken.</param>
    /// <returns>Whether it holds exactly one private key, whole.</returns>
    public static bool TryPrivateKey(string? value, [NotNullWhen(true)] out string? key, out PrivateKeyRefusal refusal)
    {
        key = null;
        refusal = PrivateKeyRefusal.NotOneWholeKey;
        string? body = null, named = null;

        for (var at = 0; value is not null && value.IndexOf(_begin, at, StringComparison.Ordinal) is >= 0 and var begin;)
        {
            var label = begin + _begin.Length;
            var labelEnd = value.IndexOf(_dashes, label, StringComparison.Ordinal);

            if (labelEnd < 0)
            {
                break;
            }

            var footer = $"-----END {value[label..labelEnd]}-----";
            var end = value.IndexOf(footer, labelEnd + _dashes.Length, StringComparison.Ordinal);

            if (end < 0)
            {
                break;
            }

            at = end + footer.Length;

            if (value.AsSpan(label, labelEnd - label).EndsWith(_privateKey, StringComparison.Ordinal))
            {
                if (key is not null)
                {
                    key = null;
                    return false;
                }

                named = value[label..labelEnd];
                key = WithoutOuterSpaces(value[begin..at]);
                body = key[(labelEnd + _dashes.Length - begin)..^footer.Length];
                key += key.Contains('\r', StringComparison.Ordinal) ? "\r\n" : "\n";
            }
        }

        if (key is null || body is null || named is null)
        {
            return false;
        }

        var lacksLineBreaks = body.Contains('\\', StringComparison.Ordinal) || body is not ['\r' or '\n', ..] || body is not [.., '\r' or '\n'];
        refusal = lacksLineBreaks ? PrivateKeyRefusal.LacksLineBreaks : WholeKey.Is(named, body) switch
        {
            true => PrivateKeyRefusal.None,
            false => PrivateKeyRefusal.NotOneWholeKey,
            null => PrivateKeyRefusal.UnknownKind,
        };
        key = refusal == PrivateKeyRefusal.None ? key : null;

        return key is not null;
    }

    private static string WithoutOuterSpaces(string block) =>
        string.Join('\n', block.Split('\n').Select(line => line is [.. var text, '\r'] ? text.Trim(' ', '\t') + "\r" : line.Trim(' ', '\t')));

    /// <summary>Only the certificates a file holds, as PEM: the ones among its text, or the one a binary file is.</summary>
    /// <param name="file">What the file holds.</param>
    /// <param name="heldKey">Whether it holds a private key too, which is left out.</param>
    /// <returns>The certificates; null when it holds none keypaste can read.</returns>
    public static string? CertificatesOf(ReadOnlySpan<byte> file, out bool heldKey)
    {
        heldKey = false;

        if (Text(file) is { } text)
        {
            heldKey = text.Contains(_privateKey + _dashes, StringComparison.Ordinal);
            return FieldFacts.CertificatesOnly(text);
        }

        try
        {
            using var certificate = X509CertificateLoader.LoadCertificate(file);
            return certificate.ExportCertificatePem() + "\n";
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>A file's text, or null when it isn't UTF-8 text.</summary>
    /// <param name="file">What the file holds.</param>
    public static string? Text(ReadOnlySpan<byte> file)
    {
        try
        {
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(file.StartsWith("\uFEFF"u8) ? file[3..] : file);
            return text.Contains('\0', StringComparison.Ordinal) ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Whether a private key is the one a certificate, a public key or a fingerprint is for.</summary>
    /// <param name="privateKey">The private key's PEM.</param>
    /// <param name="publicHalf">A PEM certificate or public key, an SSH public key's line, or a <c>SHA256:</c> fingerprint.</param>
    /// <returns>Null when keypaste can't read one of them, such as a key that asks for a passphrase.</returns>
    public static bool? Match(string? privateKey, string? publicHalf)
    {
        if (string.IsNullOrWhiteSpace(privateKey) || string.IsNullOrWhiteSpace(publicHalf))
        {
            return null;
        }

        try
        {
            if (OfPrivate(privateKey) is not { } own)
            {
                return null;
            }

            if (publicHalf.Trim() is var written && written.StartsWith("SHA256:", StringComparison.Ordinal))
            {
                return written == "SHA256:" + Convert.ToBase64String(SHA256.HashData(own)).TrimEnd('=')
                    || (FieldFacts.TryReadPrivateKey(privateKey, out var facts) && written == facts.Fingerprint);
            }

            var others = OfPublic(written);
            return others.Exists(other => own.AsSpan().SequenceEqual(other)) ? true : others.Count == 0 || others.Contains(null) ? null : false;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    // Both halves are compared as SSH writes a public key, the one form every kind here has.
    private static byte[]? OfPrivate(string pem)
    {
        if (FieldFacts.OpenSshPublicKey(pem) is { } ssh)
        {
            return ssh;
        }

        return Imported(pem);
    }

    // A file of certificates may list the issuer before the one the key is for, so each of them counts.
    private static List<byte[]?> OfPublic(string written)
    {
        if (written.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
        {
            X509Certificate2Collection certificates = [];

            try
            {
                certificates.ImportFromPem(written);
                return [.. certificates.Select(OfCertificate)];
            }
            finally
            {
                foreach (var certificate in certificates)
                {
                    certificate.Dispose();
                }
            }
        }

        if (written.Contains(_begin, StringComparison.Ordinal))
        {
            return [Imported(written)];
        }

        return written.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var body, ..] ? [Convert.FromBase64String(body)] : [];
    }

    private static byte[]? OfCertificate(X509Certificate2 certificate)
    {
        using var rsa = certificate.GetRSAPublicKey();
        using var ec = certificate.GetECDsaPublicKey();
        return rsa is not null ? OfRsa(rsa) : ec is not null ? OfEc(ec) : null;
    }

    private static byte[]? Imported(string pem)
    {
        using (var rsa = RSA.Create())
        {
            if (Imports(rsa, pem))
            {
                return OfRsa(rsa);
            }
        }

        using var ec = ECDsa.Create();
        return Imports(ec, pem) ? OfEc(ec) : null;
    }

    private static bool Imports(AsymmetricAlgorithm key, string pem)
    {
        try
        {
            key.ImportFromPem(pem);
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    private static byte[] OfRsa(RSA key)
    {
        var numbers = key.ExportParameters(includePrivateParameters: false);
        return Written("ssh-rsa"u8.ToArray(), Number(numbers.Exponent!), Number(numbers.Modulus!));
    }

    private static byte[]? OfEc(ECDsa key)
    {
        var point = key.ExportParameters(includePrivateParameters: false);

        var curve = point.Curve.Oid switch
        {
            { Value: "1.2.840.10045.3.1.7" } or { FriendlyName: "nistP256" or "ECDSA_P256" } => "nistp256",
            { Value: "1.3.132.0.34" } or { FriendlyName: "nistP384" or "ECDSA_P384" } => "nistp384",
            { Value: "1.3.132.0.35" } or { FriendlyName: "nistP521" or "ECDSA_P521" } => "nistp521",
            _ => null,
        };

        return curve is null ? null
            : Written(Encoding.ASCII.GetBytes("ecdsa-sha2-" + curve), Encoding.ASCII.GetBytes(curve), [4, .. point.Q.X!, .. point.Q.Y!]);
    }

    // SSH writes a number with no zeros before it but the one that keeps it positive.
    private static byte[] Number(byte[] number)
    {
        var bare = number.AsSpan().TrimStart((byte)0);
        return bare is [>= 0x80, ..] ? [0, .. bare] : bare.ToArray();
    }

    private static byte[] Written(params ReadOnlySpan<byte[]> parts)
    {
        using var stream = new MemoryStream();
        Span<byte> length = stackalloc byte[4];

        foreach (var part in parts)
        {
            BinaryPrimitives.WriteInt32BigEndian(length, part.Length);
            stream.Write(length);
            stream.Write(part);
        }

        return stream.ToArray();
    }
}
