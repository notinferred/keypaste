using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Core.Browser;

/// <summary>Which versions of keypaste's extension this app knows about, and how it reads the version an extension reports.</summary>
/// <remarks>
/// The app never asks a store which version it publishes (docs/network.md): it compares what the extension reports with the
/// version it was built to expect, which is raised, with the product's extension pin, only once Chrome, Edge and Firefox all
/// list that version (docs/RELEASE.md), so Update… never points at a version a browser cannot get yet.
/// </remarks>
public static class ExtensionVersions
{
    /// <summary>The longest version keypaste reads: four numbers of five digits and their dots.</summary>
    public const int MaximumLength = 23;

    /// <summary>The first version that reports itself, so one that reports nothing is older.</summary>
    public static Version FirstReporting { get; } = new(1, 0, 3, 0);

    /// <summary>The version this app expects, never above the extension it pins; an older one lacks something it relies on.</summary>
    public static Version Expected { get; } = new(1, 0, 1, 0);

    /// <summary>Reads a version as a browser's manifest writes one: one to four numbers from 0 to 65535 with no leading zero, joined by dots.</summary>
    /// <param name="text">What the extension reported.</param>
    /// <param name="version">The version, its missing numbers as zero.</param>
    /// <returns>Whether it was one.</returns>
    public static bool TryParse(string? text, [NotNullWhen(true)] out Version? version)
    {
        version = null;

        if (text is null || text.Length is 0 or > MaximumLength)
        {
            return false;
        }

        var parts = text.Split('.');

        if (parts.Length > 4 || !parts.All(IsNumber))
        {
            return false;
        }

        var numbers = parts.Select(part => int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture)).Concat(Enumerable.Repeat(0, 4 - parts.Length)).ToArray();
        version = new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    /// <summary>
    /// Whether a reported version is older than <see cref="Expected"/>; one that reported nothing is older than <see cref="FirstReporting"/>,
    /// so it is behind only once the app expects at least that.
    /// </summary>
    /// <param name="reported">The version the extension reported, or empty when its check named none.</param>
    /// <returns>True when it is behind.</returns>
    public static bool IsBehind(string reported) =>
        TryParse(reported, out var version) ? version < Expected : FirstReporting <= Expected;

    /// <summary>A version as Settings shows it: 1.0.3, with a fourth number only when it is not zero.</summary>
    /// <param name="version">The version.</param>
    /// <returns>The text.</returns>
    public static string Shown(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return version.Revision > 0 ? version.ToString() : version.ToString(3);
    }

    // A part Chrome accepts in a manifest's version.
    private static bool IsNumber(string part) =>
        part.Length is > 0 and <= 5
        && part.All(char.IsAsciiDigit)
        && (part.Length == 1 || part[0] != '0')
        && int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture) <= ushort.MaxValue;
}
