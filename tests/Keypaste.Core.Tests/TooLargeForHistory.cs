using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Makes an item larger than a vault's 6 MiB history limit, so its next edit leaves no earlier version.</summary>
internal static class TooLargeForHistory
{
    /// <summary>Attaches 3.5 MB twice. The versions before the second are still in its history.</summary>
    internal static void Make(Vault vault, EntryName item)
    {
        foreach (var part in Enumerable.Range(0, 2))
        {
            var bytes = new byte[3_500_000];
            new Random(part).NextBytes(bytes);
            using var content = new MemoryStream(bytes);
            Assert.True(vault.AddAttachment(item, $"{part}.bin", content, out _));
        }

        Assert.NotEmpty(vault.ReadHistory(item)!);
        Assert.False(vault.KeepsNextRevision(item));
    }
}
