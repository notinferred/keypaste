using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Session;

/// <summary>One key someone changed in a .env by hand.</summary>
/// <param name="Key">The key.</param>
internal sealed record HandEdit(string Key) : IDisposable
{
    /// <summary>What the file has, or null when its line is gone. Whoever asked for it disposes it.</summary>
    internal SecretField? Value { get; init; }

    public void Dispose() => Value?.Dispose();

    /// <summary>What it is about, never the value.</summary>
    /// <returns>The key.</returns>
    public override string ToString() => Key;
}
