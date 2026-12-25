using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A made-up private key of every kind keypaste takes from a paste or a file, written as the program that makes it writes it.</summary>
public static class DemoKeys
{
    public const string LockedByOpenSsl = "RSA, OpenSSL's older encrypted form";

    private const string _passphrase = "a passphrase";
    private const string _openSsh = "OPENSSH PRIVATE KEY";

    // PBKDF2's name in a key's settings, which the salt follows.
    private static readonly byte[] _derivation = [0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 1, 5, 0x0c];
    private static readonly byte[] _salt = [.. Enumerable.Range(100, 16).Select(at => (byte)at)];
    private static readonly byte[] _seed = [.. Enumerable.Range(1, 32).Select(at => (byte)at)];
    private static readonly byte[] _point = [.. Enumerable.Range(33, 32).Select(at => (byte)at)];

    private static readonly PbeParameters _locks = new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000);

    private static readonly Dictionary<string, Lazy<string>> _pems = new(StringComparer.Ordinal)
    {
        ["RSA"] = new(() => OfRsa(rsa => rsa.ExportRSAPrivateKeyPem())),
        ["RSA in PKCS#8"] = new(() => OfRsa(rsa => rsa.ExportPkcs8PrivateKeyPem())),
        ["RSA, OpenSSH"] = new(() => OfRsa(OpenSshRsa)),
        ["RSA, encrypted"] = new(() => OfRsa(rsa => rsa.ExportEncryptedPkcs8PrivateKeyPem(_passphrase, _locks))),
        [LockedByOpenSsl] = new(() => OfRsa(LockedRsa)),
        ["EC P-256"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, ec => ec.ExportECPrivateKeyPem())),
        ["EC P-256 in PKCS#8"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, ec => ec.ExportPkcs8PrivateKeyPem())),
        ["EC P-384 in PKCS#8"] = new(() => OfEc(ECCurve.NamedCurves.nistP384, ec => ec.ExportPkcs8PrivateKeyPem())),
        ["EC P-521 in PKCS#8"] = new(() => OfEc(ECCurve.NamedCurves.nistP521, ec => ec.ExportPkcs8PrivateKeyPem())),
        ["EC P-256, OpenSSH"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, OpenSshEc)),
        ["EC P-256, encrypted"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, ec => ec.ExportEncryptedPkcs8PrivateKeyPem(_passphrase, _locks))),
        ["Ed25519 in PKCS#8"] = new(() => Lines("PRIVATE KEY", [0x30, 0x2e, 2, 1, 0, 0x30, 5, 6, 3, 0x2b, 0x65, 0x70, 4, 0x22, 4, 0x20, .. _seed])),
        ["Ed25519, OpenSSH"] = new(() => OpenSshEd25519(locked: false)),
        ["Ed25519, OpenSSH, encrypted"] = new(() => OpenSshEd25519(locked: true)),
        ["Ed25519, OpenSSH, as PuTTYgen pads it"] = new(() => OpenSshEd25519(locked: false, block: 16)),
        ["DSA"] = new(() => Dsa(2039)),
    };

    // Good keys in a form whose numbers can't all be checked.
    private static readonly Dictionary<string, Lazy<string>> _unchecked = new(StringComparer.Ordinal)
    {
        ["RSA of three primes"] = new(RsaOfThree),
        ["RSA, encrypted with RC2"] = new(() => OfRsa(OfRc2)),
        ["DSA with a number no program makes"] = new(() => Dsa((BigInteger.One << 5000) + 1)),
        ["RSA without its primes"] = new(() => OfRsa(RsaWithoutPrimes)),
        ["EC without its public half"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, ec => Ec(ec, key => key.WriteObjectIdentifier("1.2.840.10045.3.1.7"), []))),
        ["EC with a short public half"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, ec => Ec(ec, key => key.WriteObjectIdentifier("1.2.840.10045.3.1.7"), Short(ec)))),
        ["EC on a curve given by its numbers"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, ec => Ec(ec, WriteP256, Long(ec)))),
        ["EC on a curve given by its numbers, in PKCS#8"] = new(() => OfEc(ECCurve.NamedCurves.nistP256, EcByNumbers)),
    };

    public static TheoryData<string> Kinds => [.. _pems.Keys];

    /// <summary>Those kinds, and good keys in a form whose numbers can't all be checked.</summary>
    public static TheoryData<string> AllKinds => [.. _pems.Keys, .. _unchecked.Keys];

    /// <summary>A well-made key of a kind with a name of its own (ML-DSA-44's) that keypaste doesn't know.</summary>
    public static string OfUnknownKind { get; } = Lines("PRIVATE KEY", [0x30, 0x34, 2, 1, 0, 0x30, 0x0b, 6, 9, 0x60, 0x86, 0x48, 1, 0x65, 3, 4, 3, 0x11, 4, 0x22, 0x80, 0x20, .. _seed]);

    /// <summary>The key of that kind, the same one each time in a run.</summary>
    public static string Pem(string kind) => (_pems.GetValueOrDefault(kind) ?? _unchecked[kind]).Value;

    /// <summary>The bytes of a key a change can hide in: what its passphrase locks and what goes with that, an Ed25519 key's own secret, or a version that may be either.</summary>
    internal static HashSet<int> Unseen(string kind, byte[] held)
    {
        if (kind == LockedByOpenSsl)
        {
            return [.. Enumerable.Range(0, held.Length)];
        }

        if (kind.EndsWith(", encrypted", StringComparison.Ordinal))
        {
            // Everything from the salt on: how the passphrase is used, the public half beside it, and what it locks.
            var salt = kind.Contains("OpenSSH", StringComparison.Ordinal) ? held.AsSpan().IndexOf(_salt) : held.AsSpan().IndexOf(_derivation) + _derivation.Length;
            return [.. Enumerable.Range(salt, held.Length - salt)];
        }

        // PKCS#8's version is 0 or 1, and either leaves the key itself the same.
        HashSet<int> unseen = kind.EndsWith("PKCS#8", StringComparison.Ordinal) ? [held.AsSpan().IndexOf<byte>([2, 1, 0]) + 2] : [];

        if (held.AsSpan().IndexOf(_seed) is >= 0 and var seed)
        {
            unseen.UnionWith(Enumerable.Range(seed, _seed.Length));
        }

        return unseen;
    }

    private static string OfRsa(Func<RSA, string> written)
    {
        using var rsa = RSA.Create(2048);
        return written(rsa);
    }

    private static string OfEc(ECCurve curve, Func<ECDsa, string> written)
    {
        using var ec = ECDsa.Create(curve);
        return written(ec);
    }

    // The key is made up and guards nothing: what matters is that the text has the form such a key has.
    private static string LockedRsa(RSA rsa)
    {
        using var cipher = Aes.Create();
        cipher.Key = _seed;
        var locked = cipher.EncryptCbc(rsa.ExportRSAPrivateKey(), _salt);
        return Lines("RSA PRIVATE KEY", locked).Replace("KEY-----\n", $"KEY-----\nProc-Type: 4,ENCRYPTED\nDEK-Info: AES-256-CBC,{Convert.ToHexString(_salt)}\n\n", StringComparison.Ordinal);
    }

    // RC2 keeps its settings as a sequence, where other ciphers keep only where they start.
    private static string OfRc2(RSA rsa)
    {
        AsnWriter key = new(AsnEncodingRules.DER);

        using (key.PushSequence())
        {
            using (key.PushSequence())
            {
                key.WriteObjectIdentifier("1.2.840.113549.1.5.13");

                using (key.PushSequence())
                {
                    using (key.PushSequence())
                    {
                        key.WriteObjectIdentifier("1.2.840.113549.1.5.12");

                        using (key.PushSequence())
                        {
                            key.WriteOctetString(_salt);
                            key.WriteInteger(2048);
                        }
                    }

                    using (key.PushSequence())
                    {
                        key.WriteObjectIdentifier("1.2.840.113549.3.2");

                        using (key.PushSequence())
                        {
                            key.WriteInteger(58);
                            key.WriteOctetString(_salt.AsSpan(0, 8));
                        }
                    }
                }
            }

            key.WriteOctetString(rsa.ExportRSAPrivateKey());
        }

        return Lines("ENCRYPTED PRIVATE KEY", key.Encode());
    }

    private static string OpenSshRsa(RSA rsa)
    {
        var numbers = rsa.ExportParameters(includePrivateParameters: true);
        byte[][] parts = [.. new[] { numbers.Modulus, numbers.Exponent, numbers.D, numbers.InverseQ, numbers.P, numbers.Q }.Select(Number)];
        return OpenSsh([.. Text("ssh-rsa"), .. Written(parts[1]), .. Written(parts[0])], [.. Text("ssh-rsa"), .. parts.SelectMany(Written)]);
    }

    private static string OpenSshEc(ECDsa ec)
    {
        var numbers = ec.ExportParameters(includePrivateParameters: true);
        byte[] open = [.. Text("ecdsa-sha2-nistp256"), .. Text("nistp256"), .. Written([4, .. numbers.Q.X!, .. numbers.Q.Y!])];
        return OpenSsh(open, [.. open, .. Written(Number(numbers.D))]);
    }

    private static string OpenSshEd25519(bool locked, int block = 8)
    {
        byte[] open = [.. Text("ssh-ed25519"), .. Written(_point)];
        return OpenSsh(open, [.. open, .. Written([.. _seed, .. _point])], locked, block);
    }

    private static string OpenSsh(byte[] open, byte[] own, bool locked = false, int block = 8)
    {
        List<byte> part = [1, 2, 3, 4, 1, 2, 3, 4, .. own, .. Text(string.Empty)];

        for (byte next = 1; part.Count % (locked ? 16 : block) != 0; next++)
        {
            part.Add(next);
        }

        byte[] ways = locked ? [.. Text("aes256-ctr"), .. Text("bcrypt"), .. Written([.. Written(_salt), 0, 0, 0, 16])] : [.. Text("none"), .. Text("none"), .. Text(string.Empty)];
        return Lines(_openSsh, [.. "openssh-key-v1\0"u8, .. ways, 0, 0, 0, 1, .. Written(open), .. Written([.. part])], 70);
    }

    // A group far too small to use, which is enough for its numbers to fit each other.
    private static string Dsa(BigInteger prime)
    {
        BigInteger order = 1019, generator = 4, secret = 777;
        AsnWriter key = new(AsnEncodingRules.DER);

        using (key.PushSequence())
        {
            foreach (var number in new[] { BigInteger.Zero, prime, order, generator, BigInteger.ModPow(generator, secret, prime), secret })
            {
                key.WriteInteger(number);
            }
        }

        return Lines("DSA PRIVATE KEY", key.Encode());
    }

    private static string RsaOfThree()
    {
        using var first = RSA.Create(2048);
        using var second = RSA.Create(2048);
        var numbers = first.ExportParameters(includePrivateParameters: true);
        BigInteger e = 65537, p = Whole(numbers.P), q = Whole(numbers.Q), r = Whole(second.ExportParameters(includePrivateParameters: true).P);
        var d = Inverse(e, (p - 1) * (q - 1) * (r - 1));
        AsnWriter key = new(AsnEncodingRules.DER);

        using (key.PushSequence())
        {
            foreach (var number in new[] { BigInteger.One, p * q * r, e, d, p, q, d % (p - 1), d % (q - 1), Inverse(q, p) })
            {
                key.WriteInteger(number);
            }

            using (key.PushSequence())
            using (key.PushSequence())
            {
                foreach (var number in new[] { r, d % (r - 1), Inverse(p * q, r) })
                {
                    key.WriteInteger(number);
                }
            }
        }

        return Lines("RSA PRIVATE KEY", key.Encode());
    }

    private static string RsaWithoutPrimes(RSA rsa)
    {
        var numbers = rsa.ExportParameters(includePrivateParameters: true);
        AsnWriter key = new(AsnEncodingRules.DER);

        using (key.PushSequence())
        {
            foreach (var number in new[] { BigInteger.Zero, Whole(numbers.Modulus), Whole(numbers.Exponent), Whole(numbers.D), 0, 0, 0, 0, 0 })
            {
                key.WriteInteger(number);
            }
        }

        return Lines("RSA PRIVATE KEY", key.Encode());
    }

    private static string Ec(ECDsa ec, Action<AsnWriter> curve, byte[] point) => Lines("EC PRIVATE KEY", EcBody(ec, curve, point));

    private static string EcByNumbers(ECDsa ec)
    {
        AsnWriter key = new(AsnEncodingRules.DER);

        using (key.PushSequence())
        {
            key.WriteInteger(0);

            using (key.PushSequence())
            {
                key.WriteObjectIdentifier("1.2.840.10045.2.1");
                WriteP256(key);
            }

            key.WriteOctetString(EcBody(ec, null, Long(ec)));
        }

        return Lines("PRIVATE KEY", key.Encode());
    }

    private static byte[] EcBody(ECDsa ec, Action<AsnWriter>? curve, byte[] point)
    {
        AsnWriter key = new(AsnEncodingRules.DER);

        using (key.PushSequence())
        {
            key.WriteInteger(1);
            key.WriteOctetString(ec.ExportParameters(includePrivateParameters: true).D!);

            if (curve is not null)
            {
                using (key.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    curve(key);
                }
            }

            if (point.Length > 0)
            {
                using (key.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1)))
                {
                    key.WriteBitString(point);
                }
            }
        }

        return key.Encode();
    }

    // P-256 by its own numbers (SEC 2, 2.4.2), as OpenSSL writes one asked for explicit parameters.
    private static void WriteP256(AsnWriter key)
    {
        using (key.PushSequence())
        {
            key.WriteInteger(1);

            using (key.PushSequence())
            {
                key.WriteObjectIdentifier("1.2.840.10045.1.1");
                key.WriteInteger(Whole(Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF")));
            }

            using (key.PushSequence())
            {
                key.WriteOctetString(Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFC"));
                key.WriteOctetString(Convert.FromHexString("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B"));
            }

            key.WriteOctetString(Convert.FromHexString("046B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C2964FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5"));
            key.WriteInteger(Whole(Convert.FromHexString("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551")));
            key.WriteInteger(1);
        }
    }

    private static byte[] Long(ECDsa ec) => ec.ExportParameters(includePrivateParameters: false).Q is var point ? [4, .. point.X!, .. point.Y!] : [];

    private static byte[] Short(ECDsa ec) => ec.ExportParameters(includePrivateParameters: false).Q is var point ? [(byte)(2 + (point.Y![^1] & 1)), .. point.X!] : [];

    private static BigInteger Whole(byte[]? number) => new(number, isUnsigned: true, isBigEndian: true);

    private static BigInteger Inverse(BigInteger number, BigInteger modulus)
    {
        BigInteger rest = modulus, next = number % modulus, held = 0, found = 1;

        while (next > 0)
        {
            var times = rest / next;
            (rest, next) = (next, rest - (times * next));
            (held, found) = (found, held - (times * found));
        }

        return held < 0 ? held + modulus : held;
    }

    private static byte[] Number(byte[]? number) => number is [>= 0x80, ..] ? [0, .. number] : number!;

    private static byte[] Text(string text) => Written(Encoding.ASCII.GetBytes(text));

    private static byte[] Written(byte[] part)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, part.Length);
        return [.. length, .. part];
    }

    private static string Lines(string label, byte[] held, int width = 64) =>
        $"-----BEGIN {label}-----\n{string.Join('\n', Convert.ToBase64String(held).Chunk(width).Select(line => new string(line)))}\n-----END {label}-----";
}
