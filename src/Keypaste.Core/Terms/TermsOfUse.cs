using System.Globalization;
using Keypaste.Core.Settings;

namespace Keypaste.Core.Terms;

/// <summary>One heading of the terms of use and its paragraphs.</summary>
public sealed record TermsSection(string Heading, IReadOnlyList<string> Paragraphs);

/// <summary>
/// The app and CLI read the same <c>terms-of-use.txt</c> and record agreement in <c>app.toml</c>
/// before signing in or making a share link on keypaste.com.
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

    /// <summary>Paragraphs before the first heading, if any.</summary>
    public IReadOnlyList<string> OpeningParagraphs { get; init; } = [];

    /// <summary>The lines to show after the date, in reading order.</summary>
    public IEnumerable<(string Text, bool IsHeading)> Body()
    {
        foreach (var paragraph in OpeningParagraphs)
        {
            yield return (paragraph, false);
        }

        foreach (var section in Sections)
        {
            yield return (section.Heading, true);
            foreach (var paragraph in section.Paragraphs)
            {
                yield return (paragraph, false);
            }
        }
    }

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

    /// <summary>Reads a title, a dated line, optional opening paragraphs and headed sections, leaving out notes.</summary>
    /// <exception cref="FormatException">The text is not in that form.</exception>
    internal static TermsOfUse Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = text.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith(_note, StringComparison.Ordinal))
            .ToList();

        if (lines.Take(2).Any(IsHeading) || !lines.Skip(2).Any(IsHeading))
        {
            throw new FormatException("the terms of use need a title, a dated line and at least one heading");
        }

        var date = lines[1].Split(' ')[^1];

        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new FormatException("the terms of use's dated line ends in no date");
        }

        List<string> opening = [];
        var paragraphs = opening;
        List<TermsSection> sections = [];

        foreach (var line in lines.Skip(2))
        {
            if (IsHeading(line))
            {
                var heading = line[_heading.Length..];
                if (string.IsNullOrWhiteSpace(heading))
                {
                    throw new FormatException("a terms of use heading is empty");
                }

                paragraphs = [];
                sections.Add(new TermsSection(heading, paragraphs));
            }
            else
            {
                paragraphs.Add(LegalLinks.WithAddresses(line));
            }
        }

        return new TermsOfUse(lines[0], lines[1], date, sections) { OpeningParagraphs = opening };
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
