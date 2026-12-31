namespace Keypaste.Model;

/// <summary>The shape of a vault's key wherever it names a file or pipe.</summary>
internal static class VaultKeys
{
    internal const int Length = 16;

    internal static bool IsValid(string text) => text.Length == Length && text.All(char.IsAsciiHexDigitLower);
}
