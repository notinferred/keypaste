using System.Collections;
using System.Reflection;
using KeePassLib;
using KeePassLib.Cryptography.KeyDerivation;

namespace Keypaste.Core.Tests;

/// <summary>Counts every derivation KeePassLib makes while it lives. For tests that run alone, since every vault in the process derives through the registry it stands in.</summary>
internal sealed class CountedDerivations : IDisposable
{
    private readonly IList _engines = (IList)typeof(KdfPool).GetField("g_l", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
    private readonly KdfEngine[] _own = [.. KdfPool.Engines];
    private int _count;

    internal CountedDerivations()
    {
        for (var at = 0; at < _own.Length; at++)
        {
            _engines[at] = new Counted(_own[at], this);
        }
    }

    internal int Count => Volatile.Read(ref _count);

    /// <summary>Called when a load or a save looks a derivation up, which a save does once it chose its key and before it reads it.</summary>
    internal Action? LookedUp { get; set; }

    /// <summary>Called with each derived key and the settings object it was derived from, once it is derived.</summary>
    internal Action<byte[], KdfParameters>? Derived { get; set; }

    public void Dispose()
    {
        for (var at = 0; at < _own.Length; at++)
        {
            _engines[at] = _own[at];
        }
    }

    private sealed class Counted(KdfEngine own, CountedDerivations by) : KdfEngine
    {
        public override PwUuid Uuid
        {
            get
            {
                by.LookedUp?.Invoke();
                return own.Uuid;
            }
        }

        public override string Name => own.Name;

        public override KdfParameters GetDefaultParameters() => own.GetDefaultParameters();

        public override void Randomize(KdfParameters p) => own.Randomize(p);

        public override byte[] Transform(byte[] pbMsg, KdfParameters p)
        {
            Interlocked.Increment(ref by._count);
            var derived = own.Transform(pbMsg, p);
            by.Derived?.Invoke(derived, p);
            return derived;
        }
    }
}
