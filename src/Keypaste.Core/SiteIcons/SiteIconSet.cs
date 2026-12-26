using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.SiteIcons;

/// <summary>One website's icons: its own and those of its products on hosts of their own, such as <c>mail.google.com</c>.</summary>
/// <remarks>
/// The answer is ASCII text, one icon a line: a host, a space, and the icon's path data on a 24-unit grid. Only an item of
/// the site asked for looks in its answer, so a line about another site draws nothing.
/// </remarks>
public sealed class SiteIconSet
{
    /// <summary>The most icons one website has.</summary>
    internal const int MaximumIcons = 64;

    private readonly string _site;
    private readonly Dictionary<string, string> _paths;

    private SiteIconSet(string site, Dictionary<string, string> paths) => (_site, _paths) = (site, paths);

    /// <summary>The answer for a website the library has no icon for.</summary>
    public static SiteIconSet None { get; } = new(string.Empty, []);

    /// <summary>How many icons it holds.</summary>
    internal int Count => _paths.Count;

    /// <summary>Its icons as <see cref="TryRead"/> reads them.</summary>
    internal string ToText() => string.Concat(_paths.Select(icon => $"{icon.Key} {icon.Value}\n"));

    /// <summary>The icon of a host: its own where the site has one for that very host, else the site's.</summary>
    /// <param name="host">The host, from <see cref="Web.IconSite.Of"/>.</param>
    /// <returns>The icon, or null when there is none or it is not path data within <see cref="IconPath"/>'s limits.</returns>
    public IconPath? For(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return (_paths.TryGetValue(host, out var path) || _paths.TryGetValue(_site, out path)) && IconPath.TryParse(path, out var icon) ? icon : null;
    }

    /// <summary>Reads an answer.</summary>
    /// <param name="site">The website asked for.</param>
    /// <param name="answer">The answer's bytes.</param>
    /// <param name="icons">Its icons, when this returns true.</param>
    /// <returns><see langword="false"/> when the answer is not such a list.</returns>
    internal static bool TryRead(string site, ReadOnlySpan<byte> answer, [NotNullWhen(true)] out SiteIconSet? icons)
    {
        icons = null;

        if (!Ascii.IsValid(answer))
        {
            return false;
        }

        Dictionary<string, string> paths = new(StringComparer.Ordinal);
        var text = Encoding.ASCII.GetString(answer);

        foreach (var range in text.AsSpan().Split('\n'))
        {
            var line = text.AsSpan(range).TrimEnd('\r');

            if (line.Length == 0)
            {
                continue;
            }

            var space = line.IndexOf(' ');

            if (space <= 0 || paths.Count == MaximumIcons)
            {
                return false;
            }

            var host = line[..space].ToString();

            paths.TryAdd(host, line[(space + 1)..].ToString());
        }

        icons = new SiteIconSet(site, paths);
        return true;
    }
}
