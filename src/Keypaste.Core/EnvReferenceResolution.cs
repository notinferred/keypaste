using System.Globalization;

namespace Keypaste.Core;

/// <summary>A reference that resolved by its variable's ID to a name it no longer spells, whose ID named nothing, or that reached what its project's record could not match back; never a value.</summary>
/// <param name="Name">The variable the file gives the child.</param>
/// <param name="Reference">The reference as the file writes it.</param>
/// <param name="Reason">What happened, in words a front end prefixes with the line.</param>
/// <param name="Rewrite">The reference to write instead, or null when there is none to offer.</param>
public sealed record EnvReferenceWarning(string Name, string Reference, string Reason, string? Rewrite);

/// <summary>
/// Resolves a <c>.env.keypaste</c> from an open vault, whole or not at all: every reference must
/// resolve, and the child gets each value under the file's name for it.
/// </summary>
/// <remarks>
/// Each profile is judged on the keys the file references from it, as the session path judges
/// them, so an unusable key the file never names refuses nothing. An entry reference is read from the vault as its file
/// holds it, never from a reserved group, with its own item's placeholders filled in, and its field
/// must hold something. A literal is never filled in. A refusal names each variable and its reference, never a value.
/// </remarks>
public static class EnvReferenceResolution
{
    /// <summary>What a resolved file is called when it names more than one project, or an entry.</summary>
    public const string MixedProject = EnvReferenceFile.FileName;

    /// <summary>What a resolved file's profile is called when it names more than one.</summary>
    public const string MixedProfile = "mixed";

    /// <summary>Resolves every line of a file.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="document">A file <see cref="EnvReferenceFile.TryParse"/> read without problems.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="toPerson">Whether the variables go to the person's own command (<see cref="FieldRelease.ReachesEnvironment"/>).</param>
    /// <returns>The variables in the file's order, or why none of them.</returns>
    public static EnvResolved Resolve(Vault vault, EnvReferenceDocument document, TimeProvider clock, bool toPerson = false)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(clock);

        var envs = document.Lines.Select(line => line.Reference).OfType<EnvReference>().ToList();
        var (project, profile) = Labels(document, envs);

        if (document.Problems.Count > 0)
        {
            return EnvResolved.Refused(
                project,
                EnvOutcome.Invalid,
                [.. document.Problems.Select(problem => new EnvProblem(string.Empty, problem.Message))],
                profile);
        }

        var state = vault.ReadSavedEnv(out var snapshot);

        if (state != SavedRead.Current)
        {
            var outcome = state switch
            {
                SavedRead.Unsaved => EnvOutcome.Unsaved,
                SavedRead.ChangedOnDisk => EnvOutcome.ChangedOnDisk,
                _ => EnvOutcome.Unreadable,
            };

            return EnvResolved.Refused(project, outcome, profile: profile);
        }

        // A reference with an ID resolves to the variable its ID names now within its own project, whatever name it spells.
        List<EnvReferenceWarning> warnings = [];
        var records = Projects.ProjectRecords.Parse(snapshot!.Records);
        var lookups = document.Lines.Select(line => line.Reference is EnvReference env ? ById(records, snapshot, line.Name, env, warnings) : default).ToList();
        var targets = lookups.Select(lookup => lookup.Target).ToList();
        envs = [.. targets.OfType<EnvReference>()];

        // Labelled by what the references resolve to, since an approval prompt shows these; a refused line keeps what it spells.
        (project, profile) = Labels(document, [.. document.Lines.Zip(targets).Select(pair => pair.Second ?? pair.First.Reference as EnvReference).OfType<EnvReference>()]);

        var now = clock.GetUtcNow();
        var sets = new Dictionary<(string Project, string Profile), EnvResolved>();
        var keysBySet = envs.GroupBy(env => (env.Project, env.Profile)).ToDictionary(
            group => group.Key,
            group => (IReadOnlyList<string>)[.. group.Select(env => env.Key).Distinct(StringComparer.Ordinal)]);
        List<EnvVariable> variables = [];
        List<EnvSource> sources = [];
        List<EnvVariable> fills = [];
        List<EnvProblem> problems = [];
        List<EnvMissing> gaps = [];
        List<EnvClash> clashes = [];
        var withheld = false;
        var live = false;

        foreach (var (line, (target, refusal)) in document.Lines.Zip(lookups))
        {
            string? value;
            string? why;
            EnvSource? source = null;
            IReadOnlyList<string> parts = [];
            var isFile = false;

            if (refusal is not null)
            {
                problems.Add(new EnvProblem(line.Name, $"({line.Reference}) {refusal}"));
                continue;
            }

            switch (target ?? line.Reference)
            {
                case EnvReference env:
                    if (!sets.TryGetValue((env.Project, env.Profile), out var set))
                    {
                        set = EnvResolution.Resolve(snapshot!, env.Project, env.Profile, keysBySet[(env.Project, env.Profile)], now, toPerson);
                        sets[(env.Project, env.Profile)] = set;
                    }

                    (value, why) = Pick(set, env);
                    parts = [.. set.FillsOf(env.Key)];
                    isFile = set.VariableOf(env.Key)?.IsFile ?? false;

                    if (why is not null && set.IsMissing(env.Key))
                    {
                        gaps.Add(new EnvMissing(line.Name, env.Project, env.Profile, env.Key, env.Id));
                    }

                    if (why is not null && set.Clashes.FirstOrDefault(clash => string.Equals(clash.Key, env.Key, StringComparison.Ordinal)) is { } clash)
                    {
                        clashes.Add(clash with { Name = line.Name });
                    }
                    live |= set.RequiresLiveApproval;

                    if (set.SourceOf(env.Key) is { } origin)
                    {
                        source = origin with { Key = line.Name };
                        Offer(warnings, line, env, Projects.ProjectRecords.IdOf(snapshot, Projects.ProjectRecords.Group(records, env.Project), origin));
                    }

                    break;

                case EntryReference entry:
                    (value, why, var named, parts) = Read(vault, snapshot!.Entries, entry, now, toPerson);

                    if (named is not null)
                    {
                        source = new EnvSource(line.Name, named.Name, entry.Field) { Item = named.Uuid };
                        live |= named.RequiresLiveApproval;
                    }

                    break;

                case StageFreeReference:
                    (value, why) = (null, "names no stage, and no stage was chosen");
                    break;

                default:
                    (value, why) = (line.Literal ?? string.Empty, null);
                    break;
            }

            if (why is not null)
            {
                problems.Add(new EnvProblem(line.Name, $"({line.Reference}) {why}"));
            }
            else if (value is null)
            {
                withheld = true;
            }
            else
            {
                variables.Add(new EnvVariable(line.Name, value!) { IsFile = isFile });
                fills.AddRange(parts.Select(part => new EnvVariable(line.Name, part)));

                if (source is not null)
                {
                    sources.Add(source);
                }
            }
        }

        Explain(records, snapshot.Entries, document, lookups, warnings);

        if (withheld && problems.Count == 0)
        {
            problems.Add(new EnvProblem(string.Empty, "a referenced stage cannot be used"));
        }

        if (problems.Count == 0 && !EnvNameRules.TryCheck(variables, out var names))
        {
            problems.Add(new EnvProblem(string.Empty, names));
        }

        return (problems.Count > 0
            ? EnvResolved.Refused(project, EnvOutcome.Unusable, problems, profile).WithMissing(gaps).WithSettling(clashes, [])
            : EnvResolved.Released(project, variables, profile, sources, live, fills)).WithWarnings(warnings);
    }

    /// <summary>What a file makes of a set released for its references: each value under the file's name for it, and each literal.</summary>
    /// <param name="document">A file whose references all name <paramref name="released"/>'s project and profile.</param>
    /// <param name="released">The set an owner released for the file's keys.</param>
    /// <param name="asked">
    /// The project the request named, which an owner that followed the keys' IDs may label the set with its name after a rename;
    /// <paramref name="released"/>'s own when null.
    /// </param>
    /// <returns>The file's variables in its order, or why none of them; a refused set is returned as it came.</returns>
    /// <remarks>For <c>keypaste run --session</c>, where the owner resolves keys and only the runner knows the file.</remarks>
    public static EnvResolved Apply(EnvReferenceDocument document, EnvResolved released, string? asked = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(released);

        if (released.Outcome != EnvOutcome.Resolved)
        {
            return released;
        }

        List<EnvVariable> variables = [];
        List<EnvVariable> fills = [];
        List<EnvProblem> problems = [];
        List<string> lacks = [];

        foreach (var line in document.Lines)
        {
            if (line.Reference is null)
            {
                variables.Add(new EnvVariable(line.Name, line.Literal ?? string.Empty));
            }
            else if (line.Reference is EnvReference env
                && string.Equals(env.Project, asked ?? released.Project, StringComparison.Ordinal)
                && string.Equals(env.Profile, released.Profile, StringComparison.Ordinal)
                && released.VariableOf(env.Key) is { } found)
            {
                variables.Add(new EnvVariable(line.Name, found.Value) { IsFile = found.IsFile });
                fills.AddRange(released.FillsOf(env.Key).Select(part => new EnvVariable(line.Name, part)));
            }
            else if (line.Reference is EnvReference absent && released.Lacks.Contains(absent.Key, StringComparer.Ordinal))
            {
                lacks.Add(line.Name);
            }
            else
            {
                problems.Add(new EnvProblem(line.Name, $"({line.Reference}) was not in the set released"));
            }
        }

        if (problems.Count == 0 && !EnvNameRules.TryCheck(variables, out var names))
        {
            problems.Add(new EnvProblem(string.Empty, names));
        }

        return problems.Count > 0
            ? EnvResolved.Refused(released.Project, EnvOutcome.Unusable, problems, released.Profile)
            : EnvResolved.Released(released.Project, variables, released.Profile, fills: fills).WithLacks(lacks);
    }

    /// <summary>A set an owner released or refused for a file's keys, with each warning under the name the file gives its key's lines.</summary>
    /// <param name="document">The file whose keys were asked for, each with one ID or none.</param>
    /// <param name="answered">The owner's answer, whose warnings name the keys it resolved.</param>
    /// <returns>The same set, its warnings named as a run opening the vault itself names them.</returns>
    public static EnvResolved Named(EnvReferenceDocument document, EnvResolved answered)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(answered);

        return answered.WithWarnings([.. answered.Warnings.SelectMany(warning =>
        {
            var lines = document.Lines.Where(line => line.Reference is EnvReference env && string.Equals(env.Key, warning.Name, StringComparison.Ordinal)).ToList();
            return lines.Count == 0 ? [warning] : lines.Select(line => warning with { Name = line.Name });
        })]);
    }

    private const string _unknownId = "names no variable in this vault, so it was resolved by its name";

    /// <summary>A file's project and profile, as a prompt shows them: the one each names, or that it names several.</summary>
    private static (string Project, string Profile) Labels(EnvReferenceDocument document, List<EnvReference> envs)
    {
        var projects = envs.Select(env => env.Project).Distinct(StringComparer.Ordinal).ToList();
        var profiles = envs.Select(env => env.Profile).Distinct(StringComparer.Ordinal).ToList();
        var project = projects.Count == 1 && envs.Count == document.Lines.Count(line => line.Reference is not null) ? projects[0] : MixedProject;
        return (project, profiles.Count == 1 ? profiles[0] : MixedProfile);
    }

    /// <summary>
    /// The variable a reference's ID names now, warning when that is under another name, or the project's name before a rename, than
    /// the reference spells; the reference as written when it has no ID, or no record in this vault knows its ID, which
    /// <see cref="Offer"/> then warns about; and a refusal when a record knows the ID but its variable is gone, ambiguous or in another
    /// project, since falling back to the name could release another value than the one the ID was written for. An ID that names
    /// another variable than the one the reference's name still names is refused too, since a prompt and a file listing show the name.
    /// </summary>
    private static (EnvReference? Target, string? Refusal) ById(
        IReadOnlyList<Projects.ProjectRecord> records, EnvSnapshot snapshot, string name, EnvReference env, List<EnvReferenceWarning> warnings)
    {
        if (env.Id is not { } id)
        {
            return (env, null);
        }

        var found = Projects.ProjectRecords.Locate(records, snapshot.Entries, id, env.Project);

        switch (found.Kind)
        {
            case Projects.VariableLookupKind.Unknown:
                warnings.Add(new EnvReferenceWarning(name, env.ToString(), $"its ID {id} {_unknownId}", null));
                return (env, null);

            case Projects.VariableLookupKind.Refused:
                return (null, found.Refusal);
        }

        var (project, key) = (found.Project!, found.Key!);

        if (string.Equals(project, env.Project, StringComparison.Ordinal) && string.Equals(key, env.Key, StringComparison.Ordinal))
        {
            return (env, null);
        }

        if (EnvResolution.Members(snapshot, env.Project, env.Profile, out _).Any(member => string.Equals(member.Key, env.Key, StringComparison.Ordinal)))
        {
            return (null, $"names {env.Project}/{env.Key} by name and {project}/{key} by its ID, two variables; write {key} to mean the one its ID names, or drop its ?id= to mean {env.Key}");
        }

        var moved = env with { Project = project, Key = key };
        warnings.Add(new EnvReferenceWarning(name, env.ToString(), $"its variable is now {project}/{key}", moved.ToString()));
        return (moved, null);
    }

    /// <summary>
    /// Warns, for each line resolved by name, of what its project's records could not match back on their own (a variable renamed
    /// elsewhere, a project split), so the person learns why a name stopped resolving.
    /// </summary>
    private static void Explain(
        IReadOnlyList<Projects.ProjectRecord> records,
        IReadOnlyList<EnvEntry> entries,
        EnvReferenceDocument document,
        IReadOnlyList<(EnvReference? Target, string? Refusal)> lookups,
        List<EnvReferenceWarning> warnings)
    {
        if (records.Count == 0)
        {
            return;
        }

        IReadOnlyList<Projects.ProjectRecordFinding>? findings = null;

        foreach (var (line, (target, _)) in document.Lines.Zip(lookups))
        {
            if (target is null)
            {
                continue;
            }

            findings ??= Projects.ProjectRecords.Plan(records, entries).Findings;

            var hit = findings.FirstOrDefault(finding => string.Equals(finding.Project, target.Project, StringComparison.Ordinal)
                && (finding.Kind == Projects.ProjectRecordFindingKind.ProjectUnmatched || string.Equals(finding.Name, target.Key, StringComparison.Ordinal)));

            if (hit is not null)
            {
                warnings.Add(new EnvReferenceWarning(line.Name, target.ToString(), hit.Text.TrimEnd('.'), null));
            }
        }
    }

    /// <summary>Gives a warning that a line's ID names nothing the reference that names its variable by the ID its record gives it now.</summary>
    private static void Offer(List<EnvReferenceWarning> warnings, ReferenceLine line, EnvReference env, string? id)
    {
        var index = warnings.FindIndex(warning => warning.Rewrite is null && string.Equals(warning.Name, line.Name, StringComparison.Ordinal));

        if (index >= 0 && id is not null)
        {
            warnings[index] = warnings[index] with { Rewrite = (env with { Id = id }).ToString() };
        }
    }

    private const string _missing = "is not in this stage's set";

    private const string _stale = "cannot be read: the vault no longer matches its file";

    /// <summary>A value, a reason, or neither when the line is withheld because another line of its profile is refused.</summary>
    private static (string? Value, string? Why) Pick(EnvResolved set, EnvReference env)
    {
        if (set.Outcome != EnvOutcome.Resolved)
        {
            if (set.Outcome != EnvOutcome.Unusable)
            {
                return (null, set.Refusal);
            }

            // The set holds only the file's keys, so each problem is reported on the line naming its
            // key; a line whose key is sound is withheld with the rest of the file.
            var own = set.ProblemsOf([env.Key]);

            if (own.Count == 0)
            {
                return (null, null);
            }

            return (null, own is [{ Reason: _missing }]
                ? $"{env.Key} {_missing}"
                : $"'{env.Project}/{env.Profile}' cannot be used: " +
                  string.Join("; ", own.Select(problem => $"{problem.Key} {problem.Reason}")));
        }

        return set.VariableOf(env.Key) is { } found
            ? (found.Value, null)
            : (null, $"{env.Key} {_missing}");
    }

    /// <summary>An entry reference's value with its item's placeholders filled in, its entry and each text filled in; or why it cannot be released.</summary>
    private static (string? Value, string? Why, EnvEntry? Entry, IReadOnlyList<string> Parts) Read(
        Vault vault, IReadOnlyList<EnvEntry> entries, EntryReference reference, DateTimeOffset now, bool toPerson)
    {
        if (ReservedGroups.IsReserved(reference.Entry.GroupPath))
        {
            return (null, "is in a group keypaste keeps for itself", null, []);
        }

        // A reference with the item's UUID finds that item whatever its name is now.
        var matches = entries
            .Where(entry => reference.Item is { } item ? string.Equals(entry.Uuid, item, StringComparison.OrdinalIgnoreCase) : entry.Name == reference.Entry)
            .ToList();

        if (matches.Count != 1)
        {
            return (null, matches.Count == 0 ? "names no item" : "names more than one item", null, []);
        }

        var found = matches[0];
        var named = found.Name with { Uuid = found.Uuid };

        // A UUID can name an item the reference's path does not, so the item found is checked too.
        if (ReservedGroups.IsReserved(named.GroupPath))
        {
            return (null, "is in a group keypaste keeps for itself", null, []);
        }

        if (found.ExpiredAt(now) is { } expires)
        {
            return (null, "expired " + expires.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture), null, []);
        }

        string value;
        var type = CredentialFields.IsCustom(reference.Field) ? found.TypeOf(reference.Field) : FieldTypes.OfRequest(reference.Field, ItemKind.None, null, isProtected: false);

        if (CredentialFields.IsCustom(reference.Field))
        {
            // Read under the same saved-state check, so a file changed since the entries were read releases nothing.
            var state = vault.ReadSavedField(named, reference.Field, out var custom);

            if (state != SavedRead.Current)
            {
                return (null, _stale, null, []);
            }

            value = custom ?? string.Empty;
        }
        else
        {
            value = found.StandardValue(reference.Field);
        }

        // A field that is itself a reference gives its source's value, under the source's type, never its own text.
        if (FieldReferences.IsReference(value))
        {
            if (vault.FollowReference(named, reference.Field) is not { } followed)
            {
                return (null, _stale, null, []);
            }

            var through = EnvResolution.Through(followed, now, forEnvironment: true, toPerson);

            return through.Value is not { } given ? (null, through.Refusal, null, [])
                : given.Length == 0 ? (null, $"has an empty {reference.Field}", null, [])
                : (given, null, found, through.Parts);
        }

        if (!FieldRelease.ReachesEnvironment(type, toPerson))
        {
            return (null, FieldRelease.Refusal(type), null, []);
        }

        IReadOnlyList<string> parts = [];

        if (KeePassPlaceholders.Holds(value))
        {
            if (vault.ReadSavedFill(named, value, out var fill) != SavedRead.Current || fill is null)
            {
                return (null, _stale, null, []);
            }

            if (fill.Value is not { } filled)
            {
                return (null, fill.Refusal, null, []);
            }

            value = filled;
            parts = fill.Parts;
        }

        if (value.Length > 0)
        {
            if (!FieldRelease.TryGiveToEnvironment(type, reference.Field, value, now, out var given, out var refusal, toPerson))
            {
                return (null, refusal, null, []);
            }

            if (FieldTypes.Of(type).Release == ReleaseForm.CurrentCode)
            {
                parts = [given];
            }

            value = given;
        }

        return value.Length == 0 ? (null, $"has an empty {reference.Field}", null, []) : (value, null, matches[0], parts);
    }
}
