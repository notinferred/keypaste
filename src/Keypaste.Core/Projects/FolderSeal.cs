using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Projects;

/// <summary>
/// Writes a folder's sealed <c>.env.keypaste</c>: a new file naming a project, a file sealed again at the person's word, or an earlier
/// file given its header and seal. Every writer of the file comes here, so none writes a stage-named reference or leaves a file unsealed.
/// </summary>
/// <remarks>
/// Each needs the project's seal key, which the first seal makes in the vault; the caller saves the vault when
/// <see cref="FolderSealText.VaultChanged"/> says so, before the file is written, so no file names a key the vault never kept.
/// </remarks>
public static class FolderSeal
{
    /// <summary>A new file for a project: its header and seal, which loads the whole chosen stage.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <returns>The file's text, or why there is none.</returns>
    public static FolderSealText New(Vault vault, string project)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        var key = ProjectSealKey.Ensure(vault, project);

        return key is { Record: { } record, Key: { } sealKey }
            ? new FolderSealText(SealedEnvFile.Write(sealKey.Key, sealKey.Id, record.Name, record.Id, []), record, key.Changed, string.Empty)
            : new FolderSealText(null, null, key.Changed, $"no item is tagged into the project '{EntryNameSanitizer.Sanitize(project).Text}'");
    }

    /// <summary>
    /// A file as it is, sealed under its project's current key: Seal, Seal again, a rotation, or an earlier file with no header, which
    /// gets one when it names nothing but references to <paramref name="project"/> and literals, each stage-named reference made stage-free.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="bytes">The file's bytes.</param>
    /// <param name="project">The project an earlier file without a header is for, or null to refuse one.</param>
    /// <returns>The file's text, or why there is none.</returns>
    public static FolderSealText Reseal(Vault vault, ReadOnlySpan<byte> bytes, string? project)
    {
        ArgumentNullException.ThrowIfNull(vault);

        switch (SealedEnvFile.TryRead(bytes, out var file, out var problem))
        {
            case SealedEnvFileRead.Refused:
                return Failed(problem);

            case SealedEnvFileRead.NoHeader:
                return project is null ? Failed(problem) : Adopted(vault, bytes, project);
        }

        if (ProjectRecords.FindById(vault, file!.ProjectId) is not { } named)
        {
            return Failed(VerifiedEnvFile.NotInVault(file.ProjectId));
        }

        if (project is not null && !string.Equals(named.Name, project, StringComparison.Ordinal))
        {
            return Failed($"it names the project '{EntryNameSanitizer.Sanitize(named.Name).Text}', not '{EntryNameSanitizer.Sanitize(project).Text}'");
        }

        var key = ProjectSealKey.Ensure(vault, named.Name);

        return key.Key is { } sealKey
            ? new FolderSealText(file.Resealed(sealKey.Key, sealKey.Id), key.Record, key.Changed, string.Empty)
            : new FolderSealText(null, null, key.Changed, $"no item is tagged into the project '{EntryNameSanitizer.Sanitize(named.Name).Text}'");
    }

    /// <summary>Writes a folder's file only while it still holds the bytes that were read, so an edit made meanwhile is never sealed unseen.</summary>
    /// <param name="found">The file, from <see cref="EnvFileDiscovery"/> or the folder's own path.</param>
    /// <param name="expected">What it held when it was read, or null for a file that must not exist yet.</param>
    /// <param name="text">The sealed text.</param>
    /// <param name="problem">Why nothing was written, otherwise empty.</param>
    /// <returns>Whether the file was written.</returns>
    public static bool TryReplace(DiscoveredEnvFile found, byte[]? expected, string text, out string problem)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(text);

        if (expected is null)
        {
            return EnvReferenceFile.TryWrite(found.Path, text, replace: false, out problem);
        }

        if (!EnvFileDiscovery.TryRead(found, out var now, out problem))
        {
            return false;
        }

        if (!now.AsSpan().SequenceEqual(expected))
        {
            problem = $"{found.Path} changed again since keypaste read it, so it was not sealed";
            return false;
        }

        return EnvReferenceFile.TryWrite(found.Path, text, replace: true, out problem);
    }

    /// <summary>
    /// What an earlier file with no header becomes once <see cref="Reseal"/> seals it for <paramref name="project"/>: its lines as the
    /// seal will cover them, shown before the person seals, and what was rewritten on the way. Reads the vault and changes nothing.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="bytes">The file's bytes.</param>
    /// <param name="project">The project the file is for.</param>
    /// <returns>The text and its rewrites, or why it cannot be sealed.</returns>
    public static FolderAdoptedText Adoption(Vault vault, ReadOnlySpan<byte> bytes, string project)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        if (!TryAdoptedLines(bytes, project, out var lines, out var rewrites, out var problem))
        {
            return new FolderAdoptedText(null, rewrites, problem);
        }

        // A project with no record yet gets its ID when the seal makes the record, so its line shows the ID as to come.
        var header = ProjectRecords.Find(vault, project) is { } record ? SealedEnvFile.Header(record.Name, record.Id) : SealedEnvFile.Header(project, "\u2026");

        return new FolderAdoptedText(string.Join('\n', [header, .. lines]), rewrites, string.Empty);
    }

    private static FolderSealText Adopted(Vault vault, ReadOnlySpan<byte> bytes, string project)
    {
        if (!TryAdoptedLines(bytes, project, out var lines, out _, out var problem))
        {
            return Failed(problem);
        }

        var key = ProjectSealKey.Ensure(vault, project);

        if (key is not { Record: { } record, Key: { } sealKey })
        {
            return new FolderSealText(null, null, key.Changed, $"no item is tagged into the project '{EntryNameSanitizer.Sanitize(project).Text}'");
        }

        return new FolderSealText(SealedEnvFile.Write(sealKey.Key, sealKey.Id, record.Name, record.Id, lines), record, key.Changed, string.Empty);
    }

    /// <summary>An earlier file's lines as a sealed file holds them, each stage-named reference made stage-free, each literal quoted to read back as itself, comments dropped.</summary>
    private static bool TryAdoptedLines(ReadOnlySpan<byte> bytes, string project, out List<string> lines, out FolderRewrites rewrites, out string problem)
    {
        lines = [];
        rewrites = new FolderRewrites(0, 0, 0);

        if (!EnvReferenceFile.TryParse(bytes, out var document))
        {
            problem = document.Problems[0].Message;
            return false;
        }

        if (!EnvReferenceFile.IsDiscoverableFor(document, project, out var what) && !(what == "no project" && document.Lines.All(line => line.Reference is null)))
        {
            problem = $"it names {what}, not only the project '{EntryNameSanitizer.Sanitize(project).Text}'";
            return false;
        }

        // Read as lines only to say what changed: a literal is re-quoted when no line of the file reads as it is written, and a comment
        // is a line starting # that no value spanning lines holds.
        var raw = DotEnv.TryDecode(bytes, out var text, out _) ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.Trim()).ToList() : [];
        var asWritten = raw.ToHashSet(StringComparer.Ordinal);
        int stageFreed = 0, requoted = 0;

        foreach (var line in document.Lines)
        {
            var written = line.Reference switch
            {
                EnvReference env => $"{line.Name}={new StageFreeReference(env.Project, env.Key, env.Id)}",
                StageFreeReference free => $"{line.Name}={free}",
                _ => $"{line.Name}={Quoted(line.Literal!)}",
            };

            lines.Add(written);

            if (line.Reference is EnvReference)
            {
                stageFreed++;
            }
            else if (line.Reference is null && !asWritten.Contains(written))
            {
                requoted++;
            }
        }

        var heldInValues = document.Lines.Sum(line => line.Literal?.Split('\n').Skip(1).Count(part => part.TrimStart().StartsWith('#', StringComparison.Ordinal)) ?? 0);
        var comments = Math.Max(0, raw.Count(line => line.StartsWith('#', StringComparison.Ordinal)) - heldInValues);
        rewrites = new FolderRewrites(stageFreed, requoted, comments);
        problem = string.Empty;
        return true;
    }

    /// <summary>A literal written so it reads back as itself: bare when it needs no quotes, single-quoted when it can be, else double-quoted with escapes.</summary>
    private static string Quoted(string literal) =>
        literal.Length > 0 && literal.All(c => !char.IsWhiteSpace(c) && c is not ('#' or '"' or '\'' or '\\' or '$'))
            ? literal
            : !literal.Contains('\'', StringComparison.Ordinal) && !literal.Contains('\n', StringComparison.Ordinal)
                ? $"'{literal}'"
                : $"\"{literal.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)}\"";

    private static FolderSealText Failed(string problem) => new(null, null, false, problem);
}

/// <summary>What sealing a folder's file made.</summary>
/// <param name="Text">The sealed file's text, or null when it could not be sealed.</param>
/// <param name="Record">The project's primary record, or null.</param>
/// <param name="VaultChanged">Whether the vault changed, as the first seal's key does, which the caller saves before writing the file.</param>
/// <param name="Problem">Why there is no text, otherwise empty.</param>
public sealed record FolderSealText(string? Text, ProjectRecord? Record, bool VaultChanged, string Problem)
{
    /// <summary>Whether there is a sealed text.</summary>
    [MemberNotNullWhen(true, nameof(Text), nameof(Record))]
    public bool Sealed => Text is not null && Record is not null;
}

/// <summary>What an earlier file with no header becomes once sealed, shown before the person seals it.</summary>
/// <param name="Text">Its lines as the seal will cover them, its new project line first (its ID written … for a project the seal gives its first record), or null when it cannot be sealed.</param>
/// <param name="Rewrites">What sealing rewrote.</param>
/// <param name="Problem">Why there is no text, otherwise empty.</param>
public sealed record FolderAdoptedText(string? Text, FolderRewrites Rewrites, string Problem);

/// <summary>What giving an earlier file its project line rewrote.</summary>
/// <param name="StageFreed">Stage-named references made stage-free.</param>
/// <param name="Requoted">Literals written differently so they read back as themselves.</param>
/// <param name="CommentsDropped">Comment lines left out.</param>
public sealed record FolderRewrites(int StageFreed, int Requoted, int CommentsDropped)
{
    /// <summary>What sealing does to the file, in one sentence for a person reading the comparison.</summary>
    public string Sentence
    {
        get
        {
            List<string> parts = [];

            if (StageFreed > 0)
            {
                parts.Add(Counted(StageFreed, "stage-named reference", "made stage-free"));
            }

            if (Requoted > 0)
            {
                parts.Add(Counted(Requoted, "literal", "re-quoted"));
            }

            if (CommentsDropped > 0)
            {
                parts.Add(Counted(CommentsDropped, "comment", "dropped"));
            }

            return parts.Count == 0
                ? "Sealing gives the file its project line, shown first; every other line stays as it is."
                : $"Sealing gives the file its project line, shown first, and rewrites what it seals: {string.Join(", ", parts)}.";
        }
    }

    private static string Counted(int n, string noun, string done) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{n} {noun}{(n == 1 ? string.Empty : "s")} {done}");
}
