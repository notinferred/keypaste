using System.Text.RegularExpressions;

namespace Keypaste.Core.Terms;

/// <summary>Web links in legal texts read without a browser.</summary>
public static partial class LegalLinks
{
    /// <summary>Keeps each link's words and puts its address beside them.</summary>
    public static string WithAddresses(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return WebLink().Replace(line, "$1 ($2)");
    }

    [GeneratedRegex(@"\[([^\]]+)\]\((https?://[^)\s]+)\)")]
    private static partial Regex WebLink();
}
