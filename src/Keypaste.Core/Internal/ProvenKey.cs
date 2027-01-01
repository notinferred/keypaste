extern alias KeePass;

using KeePass::KeePassLib.Cryptography.KeyDerivation;
using KeePass::KeePassLib.Keys;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Serialization;

namespace Keypaste.Core.Internal;

/// <summary>The key an open vault's file was opened with after its derivation, and the composite key and settings it was derived from.</summary>
/// <remarks>
/// One open vault holds one, in memory only, and saves with it instead of deriving again. It is made only from a file that opened with a key
/// derived for that opening. It stands for the very composite key object it was proven with, which nothing changes once built, so another
/// object, even of the same password, derives afresh.
/// </remarks>
internal sealed class ProvenKey
{
    /// <summary>The bytes of salt KeePassLib draws. A file another program saved with fewer gets a new salt at its next save.</summary>
    private const int _saltLength = 32;

    private readonly CompositeKey _from;
    private readonly byte[] _settings;
    private readonly byte[] _used;

    private ProvenKey(CompositeKey from, KdfParameters settings, ProtectedBinary derived, byte[] used)
    {
        _from = from;
        _settings = KdfParameters.SerializeExt(settings);
        _used = used;
        Derived = derived;
    }

    /// <summary>The derived key.</summary>
    internal ProtectedBinary Derived { get; }

    /// <summary>
    /// The key <paramref name="opened"/> just opened a file with, or null, and the key zeroed, with a hardware key in it, whose answer every save
    /// asks for anew, or with a salt shorter than KeePassLib's own.
    /// </summary>
    /// <param name="from">The composite key it was derived from.</param>
    /// <param name="settings">The key derivation's settings in the file's header, salt included.</param>
    /// <param name="opened">The load that derived the key and opened the file with it.</param>
    internal static ProvenKey? Of(CompositeKey from, KdfParameters settings, KdbxFile opened)
    {
        // Argon2 and AES-KDF name their salt alike.
        if (from.ContainsType(typeof(IChallengeResponseUserKey)) || settings.GetByteArray(Argon2Kdf.ParamSalt) is not { Length: >= _saltLength })
        {
            opened.TransformedKey.Erase();
            return null;
        }

        return new ProvenKey(from, settings, opened.TransformedKey, opened.HashOfKeyUsed);
    }

    /// <summary>Whether this is what <paramref name="key"/> derives to under <paramref name="settings"/>.</summary>
    internal bool IsOf(CompositeKey key, KdfParameters settings) =>
        ReferenceEquals(key, _from) && KdfParameters.SerializeExt(settings).AsSpan().SequenceEqual(_settings);

    /// <summary>Whether <paramref name="opened"/> opened a file with the settings in its header and the key that opened the one this was proven with, byte for byte.</summary>
    internal bool Opened(KdbxFile opened) => CryptographicOperations.FixedTimeEquals(opened.HashOfKeyUsed, _used);

    /// <summary>Zeroes the derived key and its digest. Whoever still holds either reads nothing from it.</summary>
    internal void Erase()
    {
        Derived.Erase();
        CryptographicOperations.ZeroMemory(_used);
    }
}
