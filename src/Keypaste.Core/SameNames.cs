namespace Keypaste.Core;

/// <summary>Finds what tells items of one name apart: a username only one of them has, else a web address only one has.</summary>
public static class SameNames
{
    /// <summary>Reads what tells each of several items of one name from the others.</summary>
    /// <param name="alike">Each item's username and web address.</param>
    /// <returns>Each item's own username or web address, in the same order, as the vault holds it; empty where another item has both too.</returns>
    public static IReadOnlyList<string> Tells(IReadOnlyList<(string Username, string Url)> alike)
    {
        ArgumentNullException.ThrowIfNull(alike);

        var usernames = alike.CountBy(item => item.Username, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
        var urls = alike.CountBy(item => item.Url, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);

        return [.. alike.Select(item => OnlyOne(usernames, item.Username) ? item.Username : OnlyOne(urls, item.Url) ? item.Url : string.Empty)];
    }

    private static bool OnlyOne(Dictionary<string, int> counts, string value) => value.Length > 0 && counts[value] == 1;
}
