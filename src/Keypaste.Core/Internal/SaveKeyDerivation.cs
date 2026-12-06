extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Cryptography.KeyDerivation;
using KeePass::KeePassLib.Keys;

namespace Keypaste.Core.Internal;

/// <summary>
/// Stands in for each of KeePassLib's key derivation functions so that a save derives its key once, before it takes the
/// vault's lock, and the read-back that proves its bytes open uses that same key.
/// </summary>
/// <remarks>
/// <para>
/// KeePassLib picks a new seed and derives the key inside <c>KdbxFile.Save</c>, and reading the bytes back derives it again
/// from the same seed and the same master key: two identical runs of a function built to be slow. Inside an
/// <see cref="Ahead"/>, the seed is picked and the key derived first; the save's own seed pick takes that seed, and a
/// derivation with the same input and the same parameters is answered with the key already derived, which is what the function
/// would return again. Anything else, and everything outside an <see cref="Ahead"/>, is derived by KeePassLib's own function.
/// </para>
/// <para>
/// It computes nothing itself: every key comes from the function it wraps. The key it keeps lives only until its
/// <see cref="Ahead"/> ends, on the save's own flow, and is zeroed then.
/// </para>
/// </remarks>
internal sealed class SaveKeyDerivation : KdfEngine
{
    private static readonly AsyncLocal<Ahead?> _current = new();

    private readonly KdfEngine _function;

    private SaveKeyDerivation(KdfEngine function) => _function = function;

    /// <summary>Wraps each function in KeePassLib's pool, once, before anything derives a key.</summary>
    /// <remarks>The pool hands out its own list; if a later KeePassLib hands out a copy, saves derive twice again, which <c>SaveKeyDerivationTests</c> fails.</remarks>
    internal static void Install()
    {
        if (KdfPool.Engines is not IList<KdfEngine> { IsReadOnly: false } functions)
        {
            return;
        }

        for (var i = 0; i < functions.Count; i++)
        {
            if (functions[i] is not SaveKeyDerivation)
            {
                functions[i] = new SaveKeyDerivation(functions[i]);
            }
        }
    }

    public override PwUuid Uuid => _function.Uuid;

    public override string Name => _function.Name;

    public override KdfParameters GetDefaultParameters() => _function.GetDefaultParameters();

    public override bool AreParametersWeak(KdfParameters p) => _function.AreParametersWeak(p);

    public override KdfParameters GetBestParameters(uint uMilliseconds) => _function.GetBestParameters(uMilliseconds);

    public override void Randomize(KdfParameters p)
    {
        if (_current.Value is { } ahead && ahead.TakeSeed(p))
        {
            return;
        }

        _function.Randomize(p);
    }

    public override byte[] Transform(byte[] pbMsg, KdfParameters p)
    {
        var ahead = _current.Value;

        if (ahead?.Reuse(pbMsg, p) is { } key)
        {
            return key;
        }

        var derived = _function.Transform(pbMsg, p);
        ahead?.Remember(pbMsg, p, derived);
        return derived;
    }

    /// <summary>One save's seed and key, derived before the save takes the vault's lock.</summary>
    internal sealed class Ahead : IDisposable
    {
        private readonly byte[] _before;
        private readonly KdfParameters _seeded;
        private readonly byte[] _seededBytes;
        private readonly Ahead? _outer;
        private bool _seedTaken;
        private bool _disposed;
        private byte[]? _input;
        private byte[]? _key;

        private Ahead(KdfParameters current)
        {
            _before = KdfParameters.SerializeExt(current);
            _seeded = KdfParameters.DeserializeExt(_before);
            KdfPool.Get(_seeded.KdfUuid)?.Randomize(_seeded);
            _seededBytes = KdfParameters.SerializeExt(_seeded);
            _outer = _current.Value;
        }

        /// <summary>How many keys KeePassLib's function derived while this was current, this one included.</summary>
        internal int Derivations { get; private set; }

        /// <summary>Picks a new seed for <paramref name="parameters"/> and derives <paramref name="key"/> from it, for the save that follows on this flow.</summary>
        /// <remarks>A hardware key is asked here, with the new seed, and keeps its answer for the save's own ask.</remarks>
        internal static Ahead Derive(CompositeKey key, KdfParameters parameters)
        {
            Ahead ahead = new(parameters);
            _current.Value = ahead;

            try
            {
                _ = key.GenerateKey32(ahead._seeded);
                return ahead;
            }
            catch
            {
                ahead.Dispose();
                throw;
            }
        }

        /// <summary>Gives the save's seed pick the seed derived ahead, when the vault's parameters are still the ones it was picked for.</summary>
        internal bool TakeSeed(KdfParameters parameters)
        {
            if (_seedTaken || !KdfParameters.SerializeExt(parameters).AsSpan().SequenceEqual(_before))
            {
                return false;
            }

            _seeded.CopyTo(parameters);
            _seedTaken = true;
            return true;
        }

        internal byte[]? Reuse(byte[] input, KdfParameters parameters) =>
            _key is not null && CryptographicOperations.FixedTimeEquals(input, _input!) && Seeded(parameters) ? _key.ToArray() : null;

        internal void Remember(byte[] input, KdfParameters parameters, byte[] key)
        {
            Derivations++;

            if (!_disposed && _key is null && Seeded(parameters))
            {
                _input = input.ToArray();
                _key = key.ToArray();
            }
        }

        private bool Seeded(KdfParameters parameters) => KdfParameters.SerializeExt(parameters).AsSpan().SequenceEqual(_seededBytes);

        public void Dispose()
        {
            _disposed = true;

            if (ReferenceEquals(_current.Value, this))
            {
                _current.Value = _outer;
            }

            if (_input is not null)
            {
                CryptographicOperations.ZeroMemory(_input);
            }

            if (_key is not null)
            {
                CryptographicOperations.ZeroMemory(_key);
            }

            _input = null;
            _key = null;
        }
    }
}
