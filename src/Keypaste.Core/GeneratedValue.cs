namespace Keypaste.Core;

/// <summary>One value the generator history keeps, without the value: <see cref="Vault.ReadGenerated"/> reads that on request.</summary>
/// <param name="Id">The value's entry UUID, as hex.</param>
/// <param name="Created">When it was kept.</param>
/// <param name="ItemUuid">The UUID of the item it was generated for, or null when it was generated for none.</param>
public sealed record GeneratedValue(string Id, DateTimeOffset Created, string? ItemUuid)
{
    /// <summary>The browser pairing it was generated for, or null for one the person generated in keypaste.</summary>
    public string? Browser { get; init; }
}
