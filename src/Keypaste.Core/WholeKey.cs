using System.Formats.Asn1;
using System.Numerics;

namespace Keypaste.Core;

/// <summary>
/// Whether what stands between a private key's first and last line is the whole key its first line names. A key is refused only on what is shown not to
/// fit: an encrypted part, a form that can't be checked and an Ed25519 key's own secret bytes, which may be any, are taken as they are.
/// </summary>
internal static class WholeKey
{
    // The sizes of the curves' numbers in bytes; the first three are the ones .NET can compute on everywhere.
    private static readonly Dictionary<string, (int Size, string? Ssh)> _curves = new(StringComparer.Ordinal)
    {
        ["1.2.840.10045.3.1.7"] = (32, "nistp256"),
        ["1.3.132.0.34"] = (48, "nistp384"),
        ["1.3.132.0.35"] = (66, "nistp521"),
        ["1.3.132.0.33"] = (28, null),
        ["1.3.132.0.10"] = (32, null),
        ["1.3.36.3.3.2.8.1.1.7"] = (32, null),
        ["1.3.36.3.3.2.8.1.1.8"] = (32, null),
        ["1.3.36.3.3.2.8.1.1.11"] = (48, null),
        ["1.3.36.3.3.2.8.1.1.12"] = (48, null),
        ["1.3.36.3.3.2.8.1.1.13"] = (64, null),
        ["1.3.36.3.3.2.8.1.1.14"] = (64, null),
    };

    // The ciphers OpenSSH encrypts a key with, each with the block its private part is padded to.
    private static readonly Dictionary<string, int> _sshCiphers = new(StringComparer.Ordinal)
    {
        ["aes128-ctr"] = 16,
        ["aes192-ctr"] = 16,
        ["aes256-ctr"] = 16,
        ["aes128-cbc"] = 16,
        ["aes192-cbc"] = 16,
        ["aes256-cbc"] = 16,
        ["aes128-gcm@openssh.com"] = 16,
        ["aes256-gcm@openssh.com"] = 16,
        ["chacha20-poly1305@openssh.com"] = 8,
        ["3des-cbc"] = 8,
    };

    /// <summary>Whether the body is whole; null when it is of a kind keypaste doesn't know.</summary>
    /// <param name="label">What the first line names, such as <c>RSA PRIVATE KEY</c>.</param>
    /// <param name="body">Everything between the first and the last line.</param>
    internal static bool? Is(string label, string body)
    {
        byte[]? held = null;

        try
        {
            if (body.Contains("Proc-Type:", StringComparison.Ordinal))
            {
                return IsLocked(body);
            }

            held = Convert.FromBase64String(body);

            return label switch
            {
                "PRIVATE KEY" => IsPkcs8(held),
                "ENCRYPTED PRIVATE KEY" => IsLockedPkcs8(held),
                "RSA PRIVATE KEY" => IsRsa(held),
                "EC PRIVATE KEY" => IsEc(held, null),
                "DSA PRIVATE KEY" => IsDsa(held),
                "OPENSSH PRIVATE KEY" => IsOpenSsh(held),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException or FormatException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(held);
        }
    }

    // OpenSSL's older encrypted form (RFC 1421): lines that name the cipher, an empty line, then only encrypted bytes.
    private static bool IsLocked(string body)
    {
        var lines = body.Trim().ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).ToList();
        var gap = lines.IndexOf(string.Empty);
        var cipher = lines.Find(line => line.StartsWith("DEK-Info:", StringComparison.Ordinal));

        if (gap < 0 || lines[0] != "Proc-Type: 4,ENCRYPTED" || cipher?["DEK-Info:".Length..].Split(',') is not [var name, var start])
        {
            return false;
        }

        var block = Convert.FromHexString(start.Trim()).Length;
        var length = Convert.FromBase64String(string.Concat(lines.Skip(gap))).Length;
        return length > 0 && (block is 8 or 16) && (!name.EndsWith("-CBC", StringComparison.Ordinal) || length % block == 0);
    }

    private static bool? IsLockedPkcs8(byte[] held)
    {
        var key = Sequence(held);
        var kind = key.ReadSequence();
        var name = kind.ReadObjectIdentifier();
        var settings = kind.ReadSequence();

        if (!key.TryReadPrimitiveOctetString(out var locked) || locked.IsEmpty || key.HasData || kind.HasData)
        {
            return false;
        }

        if (name != "1.2.840.113549.1.5.13")
        {
            // The older forms, which name their cipher in their own name and keep only a salt and a count.
            return name.StartsWith("1.2.840.113549.1.12.1.", StringComparison.Ordinal) || name.StartsWith("1.2.840.113549.1.5.", StringComparison.Ordinal) ? IsSalted(settings) : null;
        }

        var derivation = settings.ReadSequence();

        if (derivation.ReadObjectIdentifier() is not ("1.2.840.113549.1.5.12" or "1.3.6.1.4.1.11591.4.11"))
        {
            return null;
        }

        var isDerived = IsSalted(derivation.ReadSequence());
        var cipher = settings.ReadSequence();
        _ = cipher.ReadObjectIdentifier();
        var isBlocks = !cipher.TryReadPrimitiveOctetString(out var start) || (start.Length is 8 or 16 && locked.Length % start.Length == 0);
        return isDerived && isBlocks && !settings.HasData;
    }

    private static bool IsSalted(AsnReader settings) =>
        settings.TryReadPrimitiveOctetString(out var salt) && !salt.IsEmpty && settings.ReadInteger() > 0;

    private static bool? IsPkcs8(byte[] held)
    {
        var key = Sequence(held);
        var version = key.ReadInteger();
        var kind = key.ReadSequence();
        var name = kind.ReadObjectIdentifier();

        if (version < 0 || version > 1 || !key.TryReadPrimitiveOctetString(out var own))
        {
            return false;
        }

        while (key.HasData)
        {
            if (key.PeekTag().TagClass != TagClass.ContextSpecific)
            {
                return false;
            }

            _ = key.ReadEncodedValue();
        }

        return name switch
        {
            "1.2.840.113549.1.1.1" => NothingIn(kind) && IsRsa(own),
            "1.2.840.113549.1.1.10" => IsRsa(own),
            "1.2.840.10045.2.1" => IsEc(own, CurveIn(kind)),
            "1.2.840.10040.4.1" => IsDsaNumber(kind.ReadSequence(), own),
            "1.3.101.110" or "1.3.101.112" => !kind.HasData && IsOctets(own, 32),
            "1.3.101.111" => !kind.HasData && IsOctets(own, 56),
            "1.3.101.113" => !kind.HasData && IsOctets(own, 57),
            _ => null,
        };
    }

    private static bool NothingIn(AsnReader kind)
    {
        if (kind.HasData)
        {
            kind.ReadNull();
        }

        return !kind.HasData;
    }

    private static bool IsOctets(ReadOnlyMemory<byte> own, int length)
    {
        AsnReader key = new(own, AsnEncodingRules.DER);
        return key.TryReadPrimitiveOctetString(out var bytes) && bytes.Length == length && !key.HasData;
    }

    private static bool IsDsaNumber(AsnReader group, ReadOnlyMemory<byte> own)
    {
        _ = group.ReadInteger();
        var order = group.ReadInteger();
        AsnReader key = new(own, AsnEncodingRules.DER);
        var secret = key.ReadInteger();
        return secret > 0 && secret < order && !key.HasData;
    }

    private static bool IsRsa(ReadOnlyMemory<byte> held)
    {
        var key = Sequence(held);
        var version = key.ReadInteger();
        BigInteger n = key.ReadInteger(), e = key.ReadInteger(), d = key.ReadInteger(), p = key.ReadInteger(), q = key.ReadInteger();
        BigInteger dp = key.ReadInteger(), dq = key.ReadInteger(), inverse = key.ReadInteger();

        // More than two primes: only what the first two say is checked.
        if (version.IsOne)
        {
            var others = key.ReadSequence();
            return others.HasData && !key.HasData && p > 2 && q > 2 && (n % (p * q)).IsZero && FitExponents(e, d, p, q);
        }

        // A key may leave its primes out, each written as zero, and then nothing can be told by them.
        return version.IsZero && !key.HasData && n > 2 && e > 1 && d > 1
            && ((p.IsZero && q.IsZero && dp.IsZero && dq.IsZero && inverse.IsZero) || (FitRsa(n, e, d, p, q, inverse) && dp == d % (p - 1) && dq == d % (q - 1)));
    }

    private static bool FitRsa(BigInteger n, BigInteger e, BigInteger d, BigInteger p, BigInteger q, BigInteger inverse) =>
        p > 2 && q > 2 && n == p * q && FitExponents(e, d, p, q) && inverse > 0 && (inverse * q % p).IsOne;

    private static bool FitExponents(BigInteger e, BigInteger d, BigInteger p, BigInteger q) =>
        e > 1 && d > 1 && (e * d % (p - 1)).IsOne && (e * d % (q - 1)).IsOne;

    private static bool IsDsa(byte[] held)
    {
        var key = Sequence(held);
        var version = key.ReadInteger();
        BigInteger p = key.ReadInteger(), q = key.ReadInteger(), g = key.ReadInteger(), y = key.ReadInteger(), x = key.ReadInteger();
        return version.IsZero && !key.HasData && FitDsa(p, q, g, y, x);
    }

    private static bool FitDsa(BigInteger p, BigInteger q, BigInteger g, BigInteger y, BigInteger x) =>
        p > 2 && q > 1 && ((p - 1) % q).IsZero && g > 1 && g < p && BigInteger.ModPow(g, q, p).IsOne && x > 0 && x < q && y == BigInteger.ModPow(g, x, p);

    /// <summary>The curve's name, or empty when the key gives the curve's own numbers instead.</summary>
    private static string CurveIn(AsnReader kind)
    {
        var curve = kind.PeekTag().HasSameClassAndValue(Asn1Tag.ObjectIdentifier) ? kind.ReadObjectIdentifier() : string.Empty;

        if (curve.Length == 0)
        {
            _ = kind.ReadSequence();
        }

        kind.ThrowIfNotEmpty();
        return curve;
    }

    private static bool? IsEc(ReadOnlyMemory<byte> held, string? named)
    {
        var key = Sequence(held);
        var version = key.ReadInteger();
        Asn1Tag curveTag = new(TagClass.ContextSpecific, 0), pointTag = new(TagClass.ContextSpecific, 1);

        if (!version.IsOne || !key.TryReadPrimitiveOctetString(out var secret))
        {
            return false;
        }

        if (key.HasData && key.PeekTag().HasSameClassAndValue(curveTag))
        {
            var curve = CurveIn(key.ReadSequence(curveTag));

            if (named is { Length: > 0 } && curve.Length > 0 && named != curve)
            {
                return false;
            }

            named = named is { Length: > 0 } ? named : curve;
        }

        ReadOnlyMemory<byte> point = default;

        if (key.HasData && (!key.ReadSequence(pointTag).TryReadPrimitiveBitString(out var unused, out point) || unused != 0))
        {
            return false;
        }

        var bare = secret.TrimStart((byte)0);

        if (key.HasData || bare.IsEmpty)
        {
            return false;
        }

        return string.IsNullOrEmpty(named) ? true : _curves.TryGetValue(named, out var known) ? FitEc(named, known, bare.Span, point.Span) : null;
    }

    // A key may leave its public point out or write it short, and then only the sizes can be told.
    private static bool FitEc(string curve, (int Size, string? Ssh) known, ReadOnlySpan<byte> secret, ReadOnlySpan<byte> point)
    {
        if (secret.Length > known.Size)
        {
            return false;
        }

        return point switch
        {
            [] => true,
            [2 or 3, ..] => point.Length == 1 + known.Size,
            [4, ..] => point.Length == 1 + (2 * known.Size) && (known.Ssh is null || Signs(curve, secret, point[1..], known.Size)),
            [6 or 7, ..] => point.Length == 1 + (2 * known.Size),
            _ => false,
        };
    }

    private static bool Signs(string curve, ReadOnlySpan<byte> secret, ReadOnlySpan<byte> point, int size)
    {
        var d = new byte[size];

        try
        {
            secret.CopyTo(d.AsSpan(size - secret.Length));
            ECParameters open = new() { Curve = ECCurve.CreateFromValue(curve), Q = new ECPoint { X = point[..size].ToArray(), Y = point[size..].ToArray() } };
            var whole = open;
            whole.D = d;
            using var signer = ECDsa.Create(whole);
            using var reader = ECDsa.Create(open);
            var said = SHA256.HashData(point);
            return reader.VerifyHash(said, signer.SignHash(said));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(d);
        }
    }

    private static bool? IsOpenSsh(byte[] held)
    {
        var magic = "openssh-key-v1\0"u8;

        if (!held.AsSpan().StartsWith(magic))
        {
            return false;
        }

        SshWireReader key = new(held, magic.Length);
        var cipher = Encoding.ASCII.GetString(key.String());
        var derivation = Encoding.ASCII.GetString(key.String());
        SshWireReader options = new(key.String(), 0);

        if (key.UInt32() != 1)
        {
            return false;
        }

        var open = key.String();
        var own = key.String();

        if (cipher == "none")
        {
            return derivation == "none" && options.Rest.IsEmpty && key.Rest.IsEmpty && own.Length % 8 == 0 ? IsOpenPart(open, own) : false;
        }

        if (!_sshCiphers.TryGetValue(cipher, out var block) || derivation != "bcrypt" || PartsOf(KindOf(open)) == 0)
        {
            return null;
        }

        // A cipher that seals what it encrypts has 16 bytes more after it.
        var seal = cipher.Contains('@', StringComparison.Ordinal) ? 16 : 0;
        return !options.String().IsEmpty && options.UInt32() > 0 && options.Rest.IsEmpty
            && IsPublicPart(open) && own.Length > 0 && own.Length % block == 0 && key.Rest.Length == seal;
    }

    private static string KindOf(ReadOnlySpan<byte> open) => Encoding.ASCII.GetString(new SshWireReader(open, 0).String());

    private static bool IsPublicPart(ReadOnlySpan<byte> open)
    {
        SshWireReader half = new(open, 0);
        var kind = Encoding.ASCII.GetString(half.String());

        for (var part = 0; part < PartsOf(kind); part++)
        {
            if (half.String().IsEmpty)
            {
                return false;
            }
        }

        return half.Rest.IsEmpty;
    }

    private static int PartsOf(string kind) => kind switch
    {
        "ssh-ed25519" => 1,
        "ssh-rsa" or "sk-ssh-ed25519@openssh.com" => 2,
        "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521" => 2,
        "sk-ecdsa-sha2-nistp256@openssh.com" => 3,
        "ssh-dss" => 4,
        _ => 0,
    };

    private static bool? IsOpenPart(ReadOnlySpan<byte> open, ReadOnlySpan<byte> own)
    {
        SshWireReader half = new(open, 0), key = new(own, 0);
        var name = key.UInt32() == key.UInt32() ? key.String() : default;

        if (name.IsEmpty || !name.SequenceEqual(half.String()))
        {
            return false;
        }

        var kind = Encoding.ASCII.GetString(name);

        if (PartsOf(kind) == 0)
        {
            return null;
        }

        if (!IsPublicPart(open))
        {
            return false;
        }

        bool fits;

        switch (kind)
        {
            case "ssh-ed25519":
                var point = key.String();
                var pair = key.String();
                fits = point.Length == 32 && pair.Length == 64 && pair[32..].SequenceEqual(point) && half.String().SequenceEqual(point);
                break;
            case "ssh-rsa":
                BigInteger n = Number(key.String()), e = Number(key.String()), d = Number(key.String()), inverse = Number(key.String()), p = Number(key.String()), q = Number(key.String());
                fits = Number(half.String()) == e && Number(half.String()) == n && FitRsa(n, e, d, p, q, inverse);
                break;
            case "ssh-dss":
                BigInteger prime = Number(key.String()), order = Number(key.String()), g = Number(key.String()), y = Number(key.String()), x = Number(key.String());
                fits = Number(half.String()) == prime && Number(half.String()) == order && Number(half.String()) == g && Number(half.String()) == y && FitDsa(prime, order, g, y, x);
                break;
            case "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521":
                var curve = key.String();
                var place = key.String();
                var called = Encoding.ASCII.GetString(curve);
                var (known, size) = _curves.First(known => kind == "ecdsa-sha2-" + known.Value.Ssh);
                fits = called == size.Ssh && half.String().SequenceEqual(curve) && half.String().SequenceEqual(place)
                    && FitEc(known, size, key.String().TrimStart((byte)0), place);
                break;
            default:
                // A security key keeps the secret itself: here are only its public parts, what it is for, its flags and the handle it knows the key by.
                fits = true;

                for (var part = 0; part < PartsOf(kind); part++)
                {
                    fits &= key.String().SequenceEqual(half.String());
                }

                _ = key.Byte();
                fits &= !key.String().IsEmpty;
                _ = key.String();
                break;
        }

        _ = key.String(); // its comment
        var padding = key.Rest;

        for (var at = 0; at < padding.Length; at++)
        {
            fits &= padding[at] == at + 1;
        }

        return fits && padding.Length < 8;
    }

    private static BigInteger Number(ReadOnlySpan<byte> written) => new(written, isUnsigned: false, isBigEndian: true);

    // The whole of what is held is one sequence, with nothing cut off or left over.
    private static AsnReader Sequence(ReadOnlyMemory<byte> held)
    {
        AsnReader reader = new(held, AsnEncodingRules.DER);
        var sequence = reader.ReadSequence();
        reader.ThrowIfNotEmpty();
        return sequence;
    }
}
