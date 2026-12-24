using System.Security.Cryptography;
using System.Text;

namespace Keypaste.Core.Tests;

/// <summary>Items a fake vault holds, each with a UUID made from its path so a test can name it again by its handle.</summary>
internal static class TestItems
{
    /// <summary>The UUID a fake vault gives the item of a name.</summary>
    internal static string IdOf(EntryName name) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name.GroupPath + "/" + name.Title)))[..32];

    /// <summary>The name with its item's identity, its own where it has one.</summary>
    internal static EntryName WithId(this EntryName name) => name.Uuid is null && name.Handle is null ? name with { Uuid = IdOf(name) } : name;

    /// <summary>The handle of a fake vault's item.</summary>
    internal static string HandleOf(EntryName name) => EntryHandle.For(name.WithId());

    /// <summary>The handle of a real vault's item.</summary>
    internal static string HandleIn(Vault vault, EntryName name) => EntryHandle.For(name with { Uuid = vault.EntryUuid(name) });
}
