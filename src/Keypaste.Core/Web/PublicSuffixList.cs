namespace Keypaste.Core.Web;

/// <summary>A domain name's registrable domain, by Mozilla's Public Suffix List.</summary>
/// <remarks>
/// Both sections are read: the ICANN suffixes such as <c>co.uk</c> and the private ones such as <c>github.io</c>, which keep
/// one platform's tenants apart. The list is embedded in this assembly, its internationalised rules written as A-labels when
/// it was vendored, and read once, with no network; third_party/publicsuffix/UPSTREAM.md records its version and commit. The
/// algorithm is the list's own: an exception rule prevails, else the matching rule with the most labels, else the last label
/// alone is the suffix.
/// </remarks>
internal static class PublicSuffixList
{
    private const string _resource = "Keypaste.Core.public_suffix_list.dat";

    private const string _privateSection = "===BEGIN PRIVATE DOMAINS===";

    private static readonly Lazy<Sections> _rules = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>A domain name's public suffix with the label before it.</summary>
    /// <param name="domain">A domain name in A-labels, in any case; never an IP address, which has no registrable domain.</param>
    /// <returns>
    /// The registrable domain in lowercase, or null for a public suffix, a name that is not ASCII and a name with an empty label,
    /// such as one that starts or ends with a dot.
    /// </returns>
    /// <exception cref="InvalidOperationException">The embedded list is absent or holds a rule that is not lowercase A-labels.</exception>
    internal static string? RegistrableDomain(string? domain) =>
        Labels(domain) is { } labels ? AboveSuffix(labels, _rules.Value.All) : null;

    /// <summary>A domain name's registered name, or null for a name a platform hands out below its own, such as <c>someone.github.io</c>.</summary>
    /// <param name="domain">A domain name in A-labels, in any case.</param>
    /// <returns>
    /// The registrable domain by the ICANN suffixes alone, in lowercase, such as <c>github.io</c>; null for a public suffix and for
    /// a name under one of the private suffixes, whose holder is a stranger to the platform.
    /// </returns>
    internal static string? RegisteredName(string? domain)
    {
        if (Labels(domain) is not { } labels)
        {
            return null;
        }

        var rules = _rules.Value;

        for (var first = 1; first < labels.Length; first++)
        {
            if (rules.Hosted.Names.Contains(Suffix(labels, first)) || rules.Hosted.Wildcards.Contains(Suffix(labels, first)))
            {
                return null;
            }
        }

        return AboveSuffix(labels, rules.Icann);
    }

    /// <summary>Whether the list names a top-level name itself, such as <c>com</c> or <c>ck</c>, rather than leaving it to its default rule.</summary>
    /// <param name="label">One label in lowercase A-labels.</param>
    /// <returns><see langword="true"/> when a rule names it.</returns>
    internal static bool Names(string label) => _rules.Value.All.Names.Contains(label) || _rules.Value.All.Wildcards.Contains(label);

    /// <summary>The name's labels in lowercase, or null when it is not ASCII or has an empty one.</summary>
    private static string[]? Labels(string? domain)
    {
        if (string.IsNullOrEmpty(domain) || !Ascii.IsValid(domain))
        {
            return null;
        }

        var labels = domain.ToLowerInvariant().Split('.');
        return Array.Exists(labels, label => label.Length == 0) ? null : labels;
    }

    private static string? AboveSuffix(string[] labels, Rules rules)
    {
        var suffixLabels = SuffixLabels(labels, rules);
        return labels.Length > suffixLabels ? Suffix(labels, labels.Length - suffixLabels - 1) : null;
    }

    private static int SuffixLabels(string[] labels, Rules rules)
    {
        for (var first = 0; first < labels.Length; first++)
        {
            if (rules.Exceptions.Contains(Suffix(labels, first)))
            {
                return labels.Length - first - 1;
            }
        }

        for (var first = 0; first < labels.Length; first++)
        {
            if (rules.Names.Contains(Suffix(labels, first))
                || (first + 1 < labels.Length && rules.Wildcards.Contains(Suffix(labels, first + 1))))
            {
                return labels.Length - first;
            }
        }

        return 1;
    }

    private static string Suffix(string[] labels, int first) => string.Join('.', labels[first..]);

    private static Sections Load()
    {
        using var stream = typeof(PublicSuffixList).Assembly.GetManifestResourceStream(_resource)
            ?? throw new InvalidOperationException($"{_resource} is not embedded in Keypaste.Core");
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var sections = new Sections();
        var section = sections.Icann;

        while (reader.ReadLine() is { } line)
        {
            if (line.Contains(_privateSection, StringComparison.Ordinal))
            {
                section = sections.Hosted;
            }

            var end = line.AsSpan().IndexOfAny(' ', '\t');
            var rule = end < 0 ? line : line[..end];

            if (rule.Length > 0 && !rule.StartsWith("//", StringComparison.Ordinal))
            {
                section.Add(rule);
                sections.All.Add(rule);
            }
        }

        return sections.Hosted.Names.Count > 0 ? sections : throw new InvalidOperationException($"{_resource} has no private section");
    }

    /// <summary>The list's rules, whole and by its two sections.</summary>
    private sealed class Sections
    {
        internal Rules All { get; } = new();

        /// <summary>The suffixes registries sell names under, such as <c>co.uk</c>.</summary>
        internal Rules Icann { get; } = new();

        /// <summary>The suffixes platforms hand names out under, such as <c>github.io</c>.</summary>
        internal Rules Hosted { get; } = new();
    }

    /// <summary>A set of rules by kind, each held by the name it covers.</summary>
    private sealed class Rules
    {
        /// <summary>Rules such as <c>co.uk</c>.</summary>
        internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>Rules such as <c>*.ck</c>, held as <c>ck</c>: any one label before it.</summary>
        internal HashSet<string> Wildcards { get; } = new(StringComparer.Ordinal);

        /// <summary>Rules such as <c>!www.ck</c>, held as <c>www.ck</c>, whose suffix is all but their first label.</summary>
        internal HashSet<string> Exceptions { get; } = new(StringComparer.Ordinal);

        internal void Add(string rule)
        {
            var (set, name) = rule switch
            {
                ['!', .. var rest] => (Exceptions, rest),
                ['*', '.', .. var rest] => (Wildcards, rest),
                _ => (Names, rule),
            };

            if (!Ascii.IsValid(name)
                || !string.Equals(name, name.ToLowerInvariant(), StringComparison.Ordinal)
                || name.AsSpan().IndexOfAny('*', '!') >= 0
                || Array.Exists(name.Split('.'), label => label.Length == 0))
            {
                throw new InvalidOperationException($"the public suffix rule '{rule}' is not a name in lowercase A-labels");
            }

            set.Add(name);
        }
    }
}
