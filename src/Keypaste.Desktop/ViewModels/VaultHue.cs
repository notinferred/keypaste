using System.Security.Cryptography;
using System.Text;

namespace Keypaste.Desktop.ViewModels;

/// <summary>Which of the tiles' hues a vault takes, picked by its name, since a locked vault's file shows nothing else to pick by.</summary>
internal static class VaultHue
{
    /// <summary>A stand-in for an id, for <see cref="Controls.Monogram.Hue"/>: the same name gives the same hue on every machine and in every list.</summary>
    internal static Guid Of(string name) => new(SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16));
}
