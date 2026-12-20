namespace Keypaste.Core;

/// <summary>An item's icon as its vault stores it: a KeePass custom icon, written into the file by keypaste or another KeePass app, never fetched.</summary>
/// <remarks>
/// KeePass writes these as PNG, but whoever can write the vault decides the bytes, so they are untrusted image data: the app draws
/// them only through its one guarded decoder.
/// </remarks>
/// <param name="Id">The icon's UUID as hex, the same for every item that shows it.</param>
/// <param name="Data">The bytes as the vault holds them.</param>
public sealed record StoredIcon(string Id, ReadOnlyMemory<byte> Data);
