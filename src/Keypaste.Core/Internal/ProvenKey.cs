extern alias KeePass;

using KeePass::KeePassLib.Cryptography.KeyDerivation;
using KeePass::KeePassLib.Keys;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

/// <summary>The key an open vault's file was opened with after its derivation, and the composite key and settings it was derived from.</summary>
/// <remarks>
/// One open vault holds one, in memory only, and saves with it instead of deriving again. It is made only from a file that opened with a key
/// derived for that opening. It stands for the very composite key object it was proven with, which nothing changes once built, so another
/// object, even of the same password, derives afresh.
/// </remarks>
internal sealed class ProvenKey
{
    private readonly CompositeKey _from;
    private readonly byte[] _settings;
    private readonly byte[] _digest;

    private ProvenKey(CompositeKey from, KdfParameters settings, ProtectedBinary derived)
    {
        _from = from;
        _settings = KdfParameters.SerializeExt(settings);
        _digest = DigestOf(derived);
        Derived = derived;
    }

    /// <summary>The derived key.</summary>
    internal ProtectedBinary Derived { get; }

    /// <summary>The key a file just opened with, or null with a hardware key in it, whose answer every save asks for anew.</summary>
    /// <param name="from">The composite key it was derived from.</param>
    /// <param name="settings">The key derivation's settings in the file's header, salt included.</param>
    /// <param name="derived">The key derived to open the file.</param>
    internal static ProvenKey? Of(CompositeKey from, KdfParameters settings, ProtectedBinary derived)
    {
        if (from.ContainsType(typeof(IChallengeResponseUserKey)))
        {
            derived.Erase();
            return null;
        }

        return new ProvenKey(from, settings, derived);
    }

    /// <summary>Whether this is what <paramref name="key"/> derives to under <paramref name="settings"/>.</summary>
    internal bool IsOf(CompositeKey key, KdfParameters settings) => ReferenceEquals(key, _from) && IsUnder(settings);

    /// <summary>Whether a file with <paramref name="settings"/> in its header opens with this key's password, which needs the same settings and the key unchanged since it was proven.</summary>
    internal bool Opens(KdfParameters settings) =>
        IsUnder(settings) && CryptographicOperations.FixedTimeEquals(DigestOf(Derived), _digest);

    /// <summary>Zeroes the derived key. Whoever still holds it reads nothing from it.</summary>
    internal void Erase() => Derived.Erase();

    private bool IsUnder(KdfParameters settings) => KdfParameters.SerializeExt(settings).AsSpan().SequenceEqual(_settings);

    private static byte[] DigestOf(ProtectedBinary derived)
    {
        var bytes = derived.ReadData();

        try
        {
            return SHA256.HashData(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
