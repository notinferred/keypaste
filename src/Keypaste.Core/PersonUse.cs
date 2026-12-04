namespace Keypaste.Core;

/// <summary>A person's own use of an item: when they last copied one of its values in keypaste, and how many times, as KeePass's last access time and usage count keep it.</summary>
/// <param name="LastUsed">When the last copy was made, which is after the item's last change.</param>
/// <param name="Count">The item's usage count, which ranks items copied from at the same time; older KeePass apps added edits to it too.</param>
public sealed record PersonUse(DateTimeOffset LastUsed, ulong Count);
