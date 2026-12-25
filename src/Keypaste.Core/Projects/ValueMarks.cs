using System.Runtime.InteropServices;

namespace Keypaste.Core.Projects;

/// <summary>Tells whether two values are the same without keeping either: each value's mark is its keyed hash, under a key made for one reading and never written.</summary>
public sealed class ValueMarks : IDisposable
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(HMACSHA256.HashSizeInBytes);

    /// <summary>A value's mark, equal only to another mark of the same value from this instance.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The mark.</returns>
    public string Of(ReadOnlySpan<char> value) => Convert.ToHexString(HMACSHA256.HashData(_key, MemoryMarshal.AsBytes(value)));

    /// <inheritdoc />
    public void Dispose() => CryptographicOperations.ZeroMemory(_key);
}
