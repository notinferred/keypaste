using System.Globalization;
using Keypaste.Core.Settings;

namespace Keypaste.Core.Terms;

/// <summary>One heading of the terms of use and its paragraphs.</summary>
public sealed record TermsSection(string Heading, IReadOnlyList<string> Paragraphs);

/// <summary>
/// keypaste's terms of use for its online services, read from the one copy keypaste carries, <c>terms-of-use.txt</c>: the app and
/// the CLI ask for them the first time something needs those services, and both record the one agreement in <c>app.toml</c>.
/// </summary>
/// <param name="Title">The first line.</param>
/// <param name="Status">The line under it, which ends in their date, such as <c>Version 2026-11-19</c>.</param>
/// <param name="Version">That date, which <c>app.toml</c> records as agreed to.</param>
/// <param name="Sections">The headings and their paragraphs, in order.</param>
public sealed record TermsOfUse(string Title, string Status, string Version, IReadOnlyList<TermsSection> Sections)
{
    private const string _resource = "Keypaste.Core.Terms.terms-of-use.txt";
    private const string _note = "//";
    private const string _heading = "## ";

    private static readonly Lazy<TermsOfUse> _carried = new(ReadCarried);

    /// <summary>Where the terms are published.</summary>
    public const string Address = "https://keypaste.com/terms";

    /// <summary>The day these terms were last changed, which their version is.</summary>
    public DateOnly Updated => DateOnly.ParseExact(Version, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The terms this build carries.</summary>
    public static TermsOfUse Carried => _carried.Value;

    /// <summary>Whether <paramref name="settings"/> record an agreement to these terms; one to an earlier version is not.</summary>
    public bool AreAgreedIn(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.TermsAgreed == Version;
    }

    /// <summary><paramref name="settings"/> recording an agreement to these terms.</summary>
    public AppSettings AgreedIn(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with { TermsAgreed = Version };
    }

    /// <summary>Reads terms in the carried file's form: notes left out, a title, a dated line, then headed paragraphs.</summary>
    /// <exception cref="FormatException">The text is not in that form.</exception>
    internal static TermsOfUse Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = text.ReplaceLineEndings("\n").Split('\n')
            .Where(line => line.Length > 0 && !line.StartsWith(_note, StringComparison.Ordinal))
            .ToList();

        if (lines.Count < 3 || lines.Take(2).Any(IsHeading) || !IsHeading(lines[2]))
        {
            throw new FormatException("the terms of use start with a title, a dated line and a heading");
        }

        var date = lines[1].Split(' ')[^1];

        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new FormatException("the terms of use's dated line ends in no date");
        }

        List<(string Heading, List<string> Paragraphs)> sections = [];

        foreach (var line in lines.Skip(2))
        {
            if (IsHeading(line))
            {
                sections.Add((line[_heading.Length..], []));
            }
            else
            {
                sections[^1].Paragraphs.Add(line);
            }
        }

        return new TermsOfUse(lines[0], lines[1], date, [.. sections.Select(section => new TermsSection(section.Heading, section.Paragraphs))]);
    }

    private static bool IsHeading(string line) => line.StartsWith(_heading, StringComparison.Ordinal);

    private static TermsOfUse ReadCarried()
    {
        using var stream = typeof(TermsOfUse).Assembly.GetManifestResourceStream(_resource)
            ?? throw new InvalidOperationException("the app carries no terms of use");
        using var reader = new StreamReader(stream, Encoding.UTF8);

        return Parse(reader.ReadToEnd());
    }
}
