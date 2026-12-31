using System.Runtime.InteropServices;

namespace Keypaste.Local;

/// <summary>macOS's <c>audit_token_t</c> for a process, which names it by its id and that id's generation, so a reused id does not match it.</summary>
/// <remarks>Opaque, as Apple asks: only the system's own functions read it.</remarks>
[StructLayout(LayoutKind.Sequential, Size = 32)]
public readonly struct MacAuditToken : IEquatable<MacAuditToken>
{
    /// <summary>The token as text so a run of a program can be identified in the app.</summary>
    /// <returns>Its bytes in lowercase hex.</returns>
    public string ToHex() => Convert.ToHexStringLower(MemoryMarshal.AsBytes(new ReadOnlySpan<MacAuditToken>(in this)));

    /// <summary>Whether two tokens name the same run of the same process.</summary>
    /// <param name="left">One.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether every byte is the same.</returns>
    public static bool operator ==(MacAuditToken left, MacAuditToken right) => left.Equals(right);

    /// <summary>Whether two tokens name different runs.</summary>
    /// <param name="left">One.</param>
    /// <param name="right">The other.</param>
    /// <returns>Whether any byte differs.</returns>
    public static bool operator !=(MacAuditToken left, MacAuditToken right) => !left.Equals(right);

    /// <inheritdoc/>
    public bool Equals(MacAuditToken other) => string.Equals(ToHex(), other.ToHex(), StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is MacAuditToken other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToHex());
}
