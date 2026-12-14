using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>How one line of a changed <c>.env.keypaste</c> compares with the copy last verified on this computer.</summary>
public enum FileSealLineKind
{
    /// <summary>The line is in both.</summary>
    Same = 0,

    /// <summary>The line is new.</summary>
    Added = 1,

    /// <summary>The line was in the verified copy and is gone.</summary>
    Removed = 2,
}

/// <summary>One line of the comparison a person reads before sealing a file again.</summary>
/// <param name="Kind">How it compares.</param>
/// <param name="Text">The line, sanitized; for a literal, only its name and <c>=</c>.</param>
/// <param name="Literal">A literal's value, sanitized, which a front end masks until the person shows it; null for any other line.</param>
public sealed record FileSealLine(FileSealLineKind Kind, string Text, string? Literal);

/// <summary>
/// What a person is shown when a run or the hook found a <c>.env.keypaste</c> whose seal fails or is missing: the file compared, line
/// by line, with the copy last verified on this computer, and what a literal in it costs. Its one action is Seal again, or Seal for a
/// file with no seal.
/// </summary>
/// <remarks>
/// <para>
/// Nothing in the file is used until the person seals it, and sealing makes it the verified copy. The lines are shown, never read for
/// meaning: a line is called a literal only so its value starts masked.
/// </para>
/// <para>
/// The counts cover the whole comparison, and a comparison longer than the window shows, or with a line too long to show whole,
/// cannot be sealed here (<see cref="CanSeal"/>): nobody seals a line they were not shown. <c>keypaste project use</c> prints the
/// whole comparison instead.
/// </para>
/// </remarks>
public sealed record FileSealPrompt
{
    /// <summary>The most lines the comparison shows; the rest are counted.</summary>
    public const int MaximumLines = 200;

    /// <summary>The folder holding the file, sanitized, with the home folder written <c>~</c>.</summary>
    public required string Folder { get; init; }

    /// <summary>The project the file's ID names, by its name now, sanitized.</summary>
    public required string Project { get; init; }

    /// <summary>Whether the file has a seal line, which fails; false for a file with no seal at all.</summary>
    public required bool HasSeal { get; init; }

    /// <summary>The seal line, shortened, as the comparison ends with it; null without one.</summary>
    public string? SealLine { get; init; }

    /// <summary>When the copy compared against was verified on this computer, or null when there is none.</summary>
    public DateTimeOffset? VerifiedAt { get; init; }

    /// <summary>The comparison, at most <see cref="MaximumLines"/> lines.</summary>
    public required IReadOnlyList<FileSealLine> Lines { get; init; }

    /// <summary>How many more lines the comparison has than it shows.</summary>
    public int MoreLines { get; init; }

    /// <summary>How many added lines in the whole comparison hold a value in the clear, shown or not.</summary>
    public int AddedLiterals { get; init; }

    /// <summary>How many lines in the whole comparison are added or removed, shown or not.</summary>
    public int ChangedLines { get; init; }

    /// <summary>Whether a shown line was shortened because it is longer than a prompt draws.</summary>
    public bool HasShortenedLine { get; init; }

    /// <summary>
    /// For a file with no project line, what sealing it rewrites, in one sentence: the comparison shows the file as it will be sealed, not
    /// as it is on disk. Null for a file that already names its project, which is sealed as it is.
    /// </summary>
    public string? Rewritten { get; init; }

    /// <summary>Whether the person was shown every line whole, so Seal again may be offered; otherwise the file is reviewed in an editor.</summary>
    public bool CanSeal => MoreLines == 0 && !HasShortenedLine;

    /// <summary>What a person is told when the comparison is too long to seal from a prompt.</summary>
    public const string TooLongText =
        "This comparison has more than a prompt can show whole, so it cannot be sealed here. Review .env.keypaste in an editor, then run `keypaste project use` in its folder, which prints the whole comparison before it seals.";

    /// <summary>Who is asking: <c>keypaste run</c>, the hook, or an agent's run, and the app it runs in.</summary>
    public RequesterIdentity Identity { get; init; } = new(EnvReleasePrompt.RunnerName, null);

    /// <summary>Builds the prompt, comparing the file's lines with the verified copy's.</summary>
    /// <param name="folder">The folder holding the file, as the requester gave it.</param>
    /// <param name="project">The project's name now.</param>
    /// <param name="shownText">The file's lines, its seal line left out, from <see cref="Projects.SealedEnvFile.ShownText"/>.</param>
    /// <param name="sealLine">The file's seal line, or null for a file with none.</param>
    /// <param name="verifiedCopy">The copy last verified on this computer, or null.</param>
    /// <param name="verifiedAt">When it was verified, or null.</param>
    /// <param name="home">The person's home folder, written <c>~</c>, or null.</param>
    /// <returns>A prompt safe for any channel to render.</returns>
    public static FileSealPrompt For(string folder, string project, string shownText, string? sealLine, string? verifiedCopy, DateTimeOffset? verifiedAt, string? home)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(shownText);

        var lines = Compare(verifiedCopy is { Length: > 0 } ? verifiedCopy.Split('\n') : [], shownText.Split('\n'));
        var shown = lines.Take(MaximumLines).ToList();

        return new FileSealPrompt
        {
            Folder = FolderAllowPrompt.ShownFolder(folder, home),
            Project = EntryNameSanitizer.Sanitize(project).Text,
            HasSeal = sealLine is not null,
            SealLine = sealLine is null ? null : Shortened(sealLine),
            VerifiedAt = verifiedCopy is { Length: > 0 } ? verifiedAt : null,
            Lines = [.. shown.Select(line => Shown(line, OneLine))],
            MoreLines = Math.Max(0, lines.Count - MaximumLines),
            AddedLiterals = lines.Count(line => line.Kind == FileSealLineKind.Added && Shown(line, Whole).Literal is not null),
            ChangedLines = lines.Count(line => line.Kind != FileSealLineKind.Same),
            HasShortenedLine = shown.Any(line => !string.Equals(OneLine(line.Text), Whole(line.Text), StringComparison.Ordinal)),
        };
    }

    /// <summary>The whole comparison of a file with the copy last verified, every line whole, for a terminal that prints all of it.</summary>
    /// <param name="verifiedCopy">The copy last verified on this computer, or null to show every line as added.</param>
    /// <param name="shownText">The file's lines, its seal line left out.</param>
    /// <returns>Every line, each sanitized but never shortened, a literal's value apart.</returns>
    public static IReadOnlyList<FileSealLine> Comparison(string? verifiedCopy, string shownText)
    {
        ArgumentNullException.ThrowIfNull(shownText);

        return [.. Compare(verifiedCopy is { Length: > 0 } ? verifiedCopy.Split('\n') : [], shownText.Split('\n')).Select(line => Shown(line, Whole))];
    }

    /// <summary>The two copies' lines in order, by their longest common run of lines.</summary>
    internal static List<(FileSealLineKind Kind, string Text)> Compare(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        // Bounded: a file larger than this is shown as removed and added whole rather than compared in quadratic time.
        if ((long)before.Count * after.Count > 4_000_000)
        {
            return [.. before.Select(line => (FileSealLineKind.Removed, line)), .. after.Select(line => (FileSealLineKind.Added, line))];
        }

        var common = new int[before.Count + 1, after.Count + 1];

        for (var i = before.Count - 1; i >= 0; i--)
        {
            for (var j = after.Count - 1; j >= 0; j--)
            {
                common[i, j] = string.Equals(before[i], after[j], StringComparison.Ordinal) ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        List<(FileSealLineKind, string)> lines = [];
        int b = 0, a = 0;

        while (b < before.Count || a < after.Count)
        {
            if (b < before.Count && a < after.Count && string.Equals(before[b], after[a], StringComparison.Ordinal))
            {
                lines.Add((FileSealLineKind.Same, after[a]));
                b++;
                a++;
            }
            else if (a < after.Count && (b == before.Count || common[b, a + 1] > common[b + 1, a]))
            {
                lines.Add((FileSealLineKind.Added, after[a++]));
            }
            else
            {
                lines.Add((FileSealLineKind.Removed, before[b++]));
            }
        }

        return lines;
    }

    private static FileSealLine Shown((FileSealLineKind Kind, string Text) line, Func<string, string> sanitize)
    {
        var text = line.Text;
        var equals = text.IndexOf('=', StringComparison.Ordinal);
        var trimmed = text.TrimStart();

        if (equals > 0 && !trimmed.StartsWith('#', StringComparison.Ordinal) && !trimmed.StartsWith('[', StringComparison.Ordinal))
        {
            var value = text[(equals + 1)..].Trim().Trim('"', '\'');

            if (!value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal))
            {
                return new FileSealLine(line.Kind, sanitize(text[..(equals + 1)]), sanitize(text[(equals + 1)..]));
            }
        }

        return new FileSealLine(line.Kind, sanitize(text), null);
    }

    /// <summary>The seal line with its MAC shortened to its first and last four characters.</summary>
    private static string Shortened(string sealLine)
    {
        var parts = sealLine.Split(' ');
        var mac = parts[^1];

        if (mac.Length > 12)
        {
            parts[^1] = $"{mac[..4]}…{mac[^4..]}";
        }

        return OneLine(string.Join(' ', parts));
    }

    private static string OneLine(string text) =>
        DisplayTextSanitizer.Sanitize(text.Replace('\t', ' '), EnvRequestRules.MaximumDirectoryLength).Text;

    /// <summary>A line sanitized as <see cref="OneLine"/> does, never shortened: a file is at most <see cref="DotEnv.MaximumBytes"/>.</summary>
    private static string Whole(string text) =>
        DisplayTextSanitizer.Sanitize(text.Replace('\t', ' '), int.MaxValue).Text;
}
