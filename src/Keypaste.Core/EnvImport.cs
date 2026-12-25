using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core;

/// <summary>
/// Imports a parsed <c>.env</c> into a project's environment, all or nothing, the same way from the
/// CLI's <c>project import</c> and the app's Env profiles screen.
/// </summary>
/// <remarks>
/// Everything that could refuse a variable is checked by <see cref="Plan(EnvStore, string, string, DotEnvDocument, EntryName, bool)"/>,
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
    /// <param name="entry">The entry the file's new keys go on, which must be tagged into the environment; null to give each its own item.</param>
    /// <param name="link">Whether a variable whose value one other item's field holds is linked to that field (<see cref="LinkOffers"/>) rather than copied.</param>
    /// <returns>What importing would do, or why it cannot.</returns>
    /// <remarks>Each new variable is typed by <see cref="FieldTypeGuesser"/>, and a linked one is a <see cref="FieldType.Reference"/>.</remarks>
    /// <exception cref="ArgumentException"><paramref name="document"/> has problems.</exception>
    public static EnvWritePlan Plan(EnvStore store, string project, string profile, DotEnvDocument document, EntryName? entry = null, bool link = false)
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

        if (document.Variables.Select(v => Unstorable(v.Key, v.Value)).FirstOrDefault(refusal => refusal is not null) is { } unstorable)
        {
            return EnvWritePlan.Refused(project, profile, unstorable);
        }

        if (document.Variables.Select(v => KpReference(v.Key, v.Value)).FirstOrDefault(refusal => refusal is not null) is { } reference)
        {
            return EnvWritePlan.Refused(project, profile, reference);
        }

        // The terminal's card names what a placeholder fills in from the variable's own item, so those are the person's to approve there.
        if (document.Variables.FirstOrDefault(v => FieldReferences.TryTarget(v.Value, out _) || KeePassPlaceholders.Acts(v.Value)) is { } linked)
        {
            return EnvWritePlan.Refused(project, profile, LinkRefusal(linked.Key, linked.Value)!);
        }

        if (Collision(document.Variables) is { } collision)
        {
            return EnvWritePlan.Refused(project, profile, collision);
        }

        List<KeyValuePair<string, string>> variables = [.. document.Variables.Select(variable => KeyValuePair.Create(variable.Key, variable.Value))];
        var links = link ? store.LinkOffers(project, variables) : new Dictionary<string, EntryReference>(StringComparer.Ordinal);
        return store.Plan(project, profile, Linked(variables, links), entry, TypesOf(links, null));
    }

    /// <summary>
    /// The field each variable could be linked to rather than copied: the one field of another item that holds the same value, for a value
    /// <see cref="FieldTypeGuesser"/> would not show in the clear.
    /// </summary>
    /// <param name="store">The project's vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="document">A file <see cref="DotEnv.TryParse"/> read.</param>
    /// <returns>Each variable with an offer, by name, and the field it would link to.</returns>
    public static IReadOnlyDictionary<string, EntryReference> LinkOffers(EnvStore store, string project, DotEnvDocument document)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(document);

        return store.LinkOffers(project, [.. document.Variables.Select(variable => KeyValuePair.Create(variable.Key, variable.Value))]);
    }

    /// <summary>
    /// The <c>.env</c> text an item holds, for Import as variables: its notes when they read as a <c>.env</c> naming at least one variable,
    /// else its one attachment named <c>.env</c>, <c>*.env</c> or <c>.env.*</c>.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="item">The item.</param>
    /// <param name="text">The text, when the item holds one.</param>
    /// <param name="from">Where it came from, <c>notes</c> or the attachment's name, for a sentence about it.</param>
    /// <returns>Whether the item holds <c>.env</c> text.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static bool TryTextOf(Vault vault, EntryName item, [NotNullWhen(true)] out string? text, out string from)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(item);

        text = null;
        from = string.Empty;

        if (vault.Find(item) is not { } entry)
        {
            return false;
        }

        if (IsDotEnv(entry.Notes))
        {
            (text, from) = (entry.Notes, "notes");
            return true;
        }

        if (vault.Attachments(item)?.Where(attachment => IsDotEnvName(attachment.Name)).ToList() is [var only]
            && vault.ReadAttachment(item, only.Name) is { } bytes)
        {
            try
            {
                if (DotEnv.TryDecode(bytes, out var decoded, out _) && IsDotEnv(decoded))
                {
                    (text, from) = (decoded, only.Name);
                    return true;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an item offers Import as variables: its notes read as a <c>.env</c> naming a variable, or it has one attachment named as a
    /// <c>.env</c>, judged by name alone so no attachment is read; <see cref="TryTextOf"/> says whether that attachment holds one.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="item">The item.</param>
    /// <returns>Whether to offer it.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static bool OffersImport(Vault vault, EntryName item)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(item);

        return vault.Find(item) is { } entry
            && (IsDotEnv(entry.Notes) || vault.Attachments(item)?.Count(attachment => IsDotEnvName(attachment.Name)) == 1);
    }

    private static bool IsDotEnv(string text) =>
        text.Length > 0 && DotEnv.TryParse(text, out var document) && document.Variables.Count > 0;

    private static bool IsDotEnvName(string name) =>
        string.Equals(name, ".env", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".env", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Why a value read from a file or a paste isn't taken, or null when it is: the vault can't store its text as it is, or stored, it
    /// would make another KeePass app do something or give another field's value, and only the person links a variable to a field, in keypaste.
    /// </summary>
    internal static string? LinkRefusal(string key, string value) => Unstorable(key, value) ?? KpReference(key, value)
        ?? (KeePassPlaceholders.Acts(value) ? $"{key} {Requests.SaveRequestRules.Acts}"
        : KeePassPlaceholders.LeadsElsewhere(value) ? $"{key} holds text that names another field rather than a value; link {key} to that field in keypaste instead" : null);

    /// <summary>The variables of a file or a paste that aren't taken, by name, each with its lines and why.</summary>
    /// <param name="document">What was read.</param>
    /// <returns>One for each variable whose value isn't taken as it was read, or wouldn't be with the text cut from it as a comment.</returns>
    public static IReadOnlyDictionary<string, DotEnvProblem> Refused(DotEnvDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.Variables.Zip(document.Spans)
            .Select(read => (read.First.Key, read.Second, Why: LinkRefusal(read.First.Key, read.First.Value) ?? (read.First.Whole is { } whole ? LinkRefusal(read.First.Key, whole) : null)))
            .Where(read => read.Why is not null)
            .ToDictionary(read => read.Key, read => new DotEnvProblem(read.Second.Line, read.Why!) { LastLine = read.Second.LastLine }, StringComparer.Ordinal);
    }

    private static string? KpReference(string key, string value) => value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal)
        ? $"{key} holds a {KpReferences.Scheme} reference, which names where a value lives rather than a value" : null;

    private static string? Unstorable(string key, string value) =>
        Internal.KeePassInterop.CanHold(value) ? null : $"{key} {Requests.SaveRequestRules.Unstorable}";

    /// <summary>The variables with each linked one's value replaced by its reference.</summary>
    private static List<KeyValuePair<string, string>> Linked(IEnumerable<KeyValuePair<string, string>> variables, IReadOnlyDictionary<string, EntryReference> links) =>
        [.. variables.Select(variable => links.TryGetValue(variable.Key, out var reference) ? KeyValuePair.Create(variable.Key, FieldReferences.To(reference.Entry, reference.Field)) : variable)];

    /// <summary>Each variable typed as the person chose, and each linked one as a reference whatever was chosen.</summary>
    private static Dictionary<string, FieldType> TypesOf(IReadOnlyDictionary<string, EntryReference> links, IReadOnlyDictionary<string, FieldType>? chosen)
    {
        Dictionary<string, FieldType> types = chosen is null ? new(StringComparer.Ordinal) : new(chosen, StringComparer.Ordinal);

        foreach (var key in links.Keys)
        {
            types[key] = FieldType.Reference;
        }

        return types;
    }

    /// <summary>
    /// Plans saving pasted text, a whole <c>.env</c> or one <c>NAME=value</c>, into one stage of a project, judging each line
    /// on its own: new, replaces, unchanged or refused, by name only.
    /// </summary>
    /// <param name="store">The project's vault.</param>
    /// <param name="project">The project name.</param>
    /// <param name="stage">The stage's name.</param>
    /// <param name="text">The pasted text, read from the clipboard into memory the caller clears; nothing here keeps it.</param>
    /// <param name="choices">What the person chose for its lines; null for every line as it is.</param>
    /// <returns>Each line's row, and the write of the rows nothing refused and nobody left out.</returns>
    /// <remarks>
    /// A paste with a line the reader cannot read saves nothing, since the lines after it may not be what they look like.
    /// A <c>kp://</c> reference, and two names differing only in case, are refused by row; the vault's own refusals are
    /// <see cref="EnvStore.Plan"/>'s. Every new variable gets its own item, typed by <see cref="FieldTypeGuesser"/>, and a linked one
    /// is a <see cref="FieldType.Reference"/>.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public static EnvPastePlan PlanText(EnvStore store, string project, string stage, ReadOnlySpan<char> text, EnvImportChoices? choices = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        choices ??= EnvImportChoices.None;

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

        foreach (var variable in document.Variables)
        {
            if (Unstorable(variable.Key, variable.Value) is { } refusal)
            {
                refusals[variable.Key] = refusal;
            }
        }

        foreach (var variable in document.Variables)
        {
            if (LinkRefusal(variable.Key, variable.Value) is { } refusal)
            {
                refusals.TryAdd(variable.Key, refusal);
            }
        }

        List<KeyValuePair<string, string>> kept = [.. document.Variables.Where(variable => !refusals.ContainsKey(variable.Key)).Select(variable => KeyValuePair.Create(variable.Key, variable.Value))];
        var offers = store.LinkOffers(project, kept);
        var links = offers.Where(offer => choices.Linked.Contains(offer.Key)).ToDictionary(StringComparer.Ordinal);
        var types = TypesOf(links, choices.Types);
        var write = store.PlanEach(project, stage, Linked(kept, links), types, out var vaultRefusals);

        foreach (var (key, reason) in vaultRefusals)
        {
            refusals.TryAdd(key, reason);
        }

        var notes = document.Notes.ToLookup(note => note.Key, note => note.Kind, StringComparer.Ordinal);
        List<EnvPasteRow> rows = [];

        foreach (var variable in document.Variables)
        {
            if (refusals.TryGetValue(variable.Key, out var reason) || write.For(variable.Key) is not { } key)
            {
                rows.Add(new EnvPasteRow(variable.Key, variable.Line, EnvPasteChange.Refused, reason ?? write.Refusal ?? string.Empty) { Notes = [.. notes[variable.Key]] });
                continue;
            }

            rows.Add(new EnvPasteRow(variable.Key, variable.Line, Pasted(key.Change), string.Empty)
            {
                AlsoIn = key.AlsoIn,
                Entry = key.Entry,
                IsOwnItem = key.IsOwnItem,
                Type = key.Type,
                TypeGuessed = key.TypeGuessed,
                HeldType = key.HeldType,
                LinkTo = offers.GetValueOrDefault(variable.Key),
                IsLinked = links.ContainsKey(variable.Key),
                IsLeftOut = choices.LeftOut.Contains(variable.Key),
                Notes = [.. notes[variable.Key]],
            });
        }

        if (rows.Any(row => row.IsLeftOut))
        {
            // Every row above is judged whether or not it is left out, so what one would do still shows; only the write goes without it.
            write = store.PlanEach(project, stage, Linked(kept.Where(variable => !choices.LeftOut.Contains(variable.Key)), links), types, out _);
        }

        return new EnvPastePlan(rows, document.Notes, write, write.Refusal) { CommentLines = document.CommentLines };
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
