using System.Security.Cryptography;
using System.Text;
using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One environment as the list shows it: its tile, its name and a line such as "3 stages · ~/code/acme-api".</summary>
/// <param name="Name">The environment, as the vault holds it.</param>
/// <param name="Subtitle">Its stages and its folder on this computer.</param>
internal sealed record EnvListRow(string Name, string Subtitle)
{
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    internal string Initials => InitialsOf(DisplayName);

    internal Guid Hue => HueOf(Name);

    /// <summary>Two letters for a tile: the first of its first two words, or its first two.</summary>
    internal static string InitialsOf(string displayName)
    {
        var words = displayName.Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
        var letters = words.Length >= 2 ? $"{words[0][0]}{words[1][0]}" : displayName.Length >= 2 ? displayName[..2] : displayName;

        return letters.ToUpperInvariant();
    }

    /// <summary>The tile's hue from the name, so an environment keeps its colour wherever it is drawn.</summary>
    internal static Guid HueOf(string name) => new(SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16));

    /// <summary>What a screen reader says for the row: its name and its line.</summary>
    public override string ToString() => $"{DisplayName}, {Subtitle}";
}
