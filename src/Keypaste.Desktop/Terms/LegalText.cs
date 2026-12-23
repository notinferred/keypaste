using System.Reflection;
using Keypaste.Core;
using Keypaste.Core.Terms;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Terms;

/// <summary>A legal text the app carries whole, to read in the app: the terms of use, the privacy notice or the licences.</summary>
/// <param name="Name">What the app calls it, as the row that opens it does.</param>
/// <param name="Title">Its first line.</param>
/// <param name="Status">The line under that, such as its date; empty for none.</param>
/// <param name="Blocks">Its headings and paragraphs, in order.</param>
internal sealed record LegalText(string Name, string Title, string Status, IReadOnlyList<LegalBlock> Blocks)
{
    /// <summary>More blocks than this and only the ones in view are built.</summary>
    private const int _long = 400;

    private static readonly Lazy<LegalText> _privacy = new(ReadPrivacy);
    private static readonly Lazy<LegalText> _licences = new(ReadLicences);

    /// <summary>keypaste's terms of use.</summary>
    internal static LegalText Terms => Of(TermsOfUse.Carried);

    /// <summary>What keypaste sends and keeps, <c>PRIVACY.md</c>.</summary>
    internal static LegalText Privacy => _privacy.Value;

    /// <summary>keypaste's copyright, licence and lack of warranty, the licence whole, then every third party's notice.</summary>
    internal static LegalText Licences => _licences.Value;

    /// <summary>The copyright the build carries.</summary>
    internal static string Copyright =>
        typeof(LegalText).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "Copyright keypaste";

    /// <summary>Where it is published, for one the app offers to open there.</summary>
    internal Uri? Published { get; init; }

    internal bool HasStatus => Status.Length > 0;

    internal bool IsLong => Blocks.Count > _long;

    /// <summary><paramref name="terms"/> as a text to read.</summary>
    internal static LegalText Of(TermsOfUse terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return new(Strings.TermsOfUse, terms.Title, UseText.LastUpdated(terms.Updated), Spaced(terms.Sections.SelectMany(section => section.Paragraphs.Select(paragraph => new LegalBlock(LegalMarkdown.Bulleted(paragraph))).Prepend(new LegalBlock(section.Heading, IsHeading: true)))))
        {
            Published = new Uri(TermsOfUse.Address),
        };
    }

    private static LegalText ReadPrivacy()
    {
        var blocks = LegalMarkdown.Read(Carried("PRIVACY.md"));
        return new(Strings.PrivacyNotice, blocks[0].Text, blocks[1].Text.TrimEnd('.'), Spaced(blocks.Skip(2)));
    }

    private static LegalText ReadLicences()
    {
        // Its first lines name it.
        var licence = LegalMarkdown.Plain(Carried("LICENSE"));

        return new(Strings.Licences, Strings.Licences, string.Empty, Spaced(
        [
            new LegalBlock($"keypaste {CoreInfo.Version}", IsHeading: true),
            new LegalBlock(Copyright),
            new LegalBlock(Strings.FreeSoftwareUnderTheGNUAfferoGeneralXba93e5),
            new LegalBlock(Strings.LicenceNoWarranty),
            licence[0] with { IsHeading = true },
            .. licence.Skip(1),
            .. LegalMarkdown.Read(Carried("THIRD_PARTY_NOTICES.md")),
        ]));
    }

    private static List<LegalBlock> Spaced(IEnumerable<LegalBlock> blocks)
    {
        List<LegalBlock> spaced = [];

        foreach (var block in blocks)
        {
            spaced.Add(block with { FollowsHeading = spaced.Count > 0 && spaced[^1].IsHeading });
        }

        return spaced;
    }

    private static string Carried(string name)
    {
        using var stream = typeof(LegalText).Assembly.GetManifestResourceStream("Keypaste.Desktop.Legal." + name)
            ?? throw new InvalidOperationException($"the app carries no {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
