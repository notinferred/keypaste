namespace Keypaste.Core;

/// <summary>
/// Imports a parsed <c>.env</c> into a project's environment, all or nothing, the same way from the
/// CLI's <c>project import</c> and the app's Env profiles screen.
/// </summary>
/// <remarks>
/// Everything that could refuse a variable is checked by <see cref="Plan(EnvStore, string, string, DotEnvDocument, EntryName)"/>,
/// before anybody is asked to confirm, so a confirmed import either writes the whole plan through
/// <see cref="EnvStore.TryApply"/> or nothing.
/// </remarks>
public static class EnvImport
{
    /// <summary>Plans an import into a project's <c>dev</c> environment.</summary>
    /// <param name="store">The project's vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="document">A file <see cref="DotEnv.TryParse"/> read without problems.</param>
    /// <returns>What importing would do, or why it cannot.</returns>
    /// <exception cref="ArgumentException"><paramref name="document"/> has problems.</exception>
    public static EnvWritePlan Plan(EnvStore store, string project, DotEnvDocument document) =>
        Plan(store, project, EnvProfileNames.Default, document);

    /// <summary>Plans an import into one environment of a project.</summary>
    /// <param name="store">The project's vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="profile">The environment's name.</param>
    /// <param name="document">A file <see cref="DotEnv.TryParse"/> read without problems.</param>
    /// <param name="entry">The entry the file's new keys go on, which must be tagged into the environment; null for the home entry.</param>
    /// <returns>What importing would do, or why it cannot.</returns>
    /// <exception cref="ArgumentException"><paramref name="document"/> has problems.</exception>
    public static EnvWritePlan Plan(EnvStore store, string project, string profile, DotEnvDocument document, EntryName? entry = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(document);

        if (document.Problems.Count > 0)
        {
            throw new ArgumentException("a file with problems is never imported", nameof(document));
        }

        if (!ProjectTag.TryFor(project, profile, out _, out var invalid))
        {
            return EnvWritePlan.Refused(project, profile, invalid);
        }

        if (document.Variables.FirstOrDefault(v => v.Value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal)) is { } reference)
        {
            return EnvWritePlan.Refused(project, profile,
                $"{reference.Key} holds a {KpReferences.Scheme} reference: this is a reference file ({EnvReferenceFile.FileName}); use it with `run --env-file`, not import");
        }

        if (Collision(document.Variables) is { } collision)
        {
            return EnvWritePlan.Refused(project, profile, collision);
        }

        return store.Plan(project, profile, [.. document.Variables.Select(variable => KeyValuePair.Create(variable.Key, variable.Value))], entry);
    }

    /// <summary>
    /// Plans saving pasted text, a whole <c>.env</c> or one <c>NAME=value</c>, into one stage of a project, judging each line
    /// on its own: new, replaces, unchanged or refused, by name only.
    /// </summary>
    /// <param name="store">The project's vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="stage">The stage's name.</param>
    /// <param name="text">The pasted text, read from the clipboard into memory the caller clears; nothing here keeps it.</param>
    /// <returns>Each line's row, and the write of the rows nothing refused.</returns>
    /// <remarks>
    /// A paste with a line the reader cannot read saves nothing, since the lines after it may not be what they look like.
    /// A <c>kp://</c> reference, and two names differing only in case, are refused by row; the vault's own refusals are
    /// <see cref="EnvStore.Plan"/>'s. Every new key goes on <see cref="EnvStore.HomeFor"/>'s entry.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public static EnvPastePlan PlanText(EnvStore store, string project, string stage, ReadOnlySpan<char> text)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        if (!ProjectTag.TryFor(project, stage, out _, out var invalid))
        {
            return Refused(project, stage, [], [], invalid);
        }

        // The parser takes a string, as every .env read does; SecretBuffer's remarks state what that costs.
        if (!DotEnv.TryParse(new string(text), out var document))
        {
            return Refused(
                project,
                stage,
                [.. document.Problems.Select(problem => new EnvPasteRow(string.Empty, problem.Line, EnvPasteChange.Refused, problem.Message))],
                document.Notes,
                $"{string.Join("; ", document.Problems.Select(problem => problem.Message))}; nothing was saved");
        }

        if (document.Variables.Count == 0)
        {
            return Refused(project, stage, [], document.Notes, "the paste holds no NAME=value line");
        }

        Dictionary<string, string> refusals = new(StringComparer.Ordinal);
        var cases = document.Variables.GroupBy(variable => variable.Key, StringComparer.OrdinalIgnoreCase).Where(same => same.Count() > 1);

        foreach (var same in cases)
        {
            foreach (var variable in same)
            {
                refusals[variable.Key] = $"the paste sets both {string.Join(" and ", same.Select(other => $"'{other.Key}'"))}, which differ only in case";
            }
        }

        foreach (var variable in document.Variables.Where(variable => variable.Value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal)))
        {
            refusals.TryAdd(variable.Key, $"{variable.Key} holds a {KpReferences.Scheme} reference, which names where a value lives rather than a value");
        }

        var write = store.PlanEachAtHome(
            project,
            stage,
            [.. document.Variables.Where(variable => !refusals.ContainsKey(variable.Key)).Select(variable => KeyValuePair.Create(variable.Key, variable.Value))],
            out var vaultRefusals);

        foreach (var (key, reason) in vaultRefusals)
        {
            refusals.TryAdd(key, reason);
        }

        var planned = write.Keys.ToDictionary(key => key.Key, StringComparer.Ordinal);
        List<EnvPasteRow> rows = [];

        foreach (var variable in document.Variables)
        {
            if (refusals.TryGetValue(variable.Key, out var reason) || !planned.TryGetValue(variable.Key, out var key))
            {
                rows.Add(new EnvPasteRow(variable.Key, variable.Line, EnvPasteChange.Refused, reason ?? write.Refusal ?? string.Empty));
                continue;
            }

            rows.Add(new EnvPasteRow(variable.Key, variable.Line, Pasted(key.Change), string.Empty) { AlsoIn = key.AlsoIn, Entry = key.Entry, IsOwnItem = key.IsOwnItem });
        }

        return new EnvPastePlan(rows, document.Notes, write, write.Refusal);
    }

    private static EnvPasteChange Pasted(EnvWriteChange change) => change switch
    {
        EnvWriteChange.New => EnvPasteChange.New,
        EnvWriteChange.Replaces => EnvPasteChange.Replaces,
        _ => EnvPasteChange.Unchanged,
    };

    private static EnvPastePlan Refused(string project, string stage, IReadOnlyList<EnvPasteRow> rows, IReadOnlyList<DotEnvNote> notes, string refusal) =>
        new(rows, notes, EnvWritePlan.Refused(project, stage, refusal), refusal);

    /// <summary>Finds a pair of names in the file that differ only in case.</summary>
    /// <remarks>
    /// Two such names are two variables on Linux and one on Windows, so there is no import that
    /// means the same thing everywhere. <see cref="EnvStore.Plan"/> refuses one that collides with
    /// the vault the same way.
    /// </remarks>
    private static string? Collision(IReadOnlyList<DotEnvVariable> variables)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var variable in variables)
        {
            if (seen.TryGetValue(variable.Key, out var other) &&
                !string.Equals(other, variable.Key, StringComparison.Ordinal))
            {
                return $"the file sets both '{other}' and '{variable.Key}', which differ only in case";
            }

            seen[variable.Key] = variable.Key;
        }

        return null;
    }
}
