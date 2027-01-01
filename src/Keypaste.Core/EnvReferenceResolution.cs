using System.Globalization;

namespace Keypaste.Core;

/// <summary>
/// Resolves the references an agent's run names from an open vault, whole or not at all: every reference must
/// resolve, and the child gets each value under the name the run gives it.
/// </summary>
/// <remarks>
/// Each profile is judged on the keys the run names from it, so an unusable key it never names refuses nothing. An entry reference is read from the vault as its file
/// holds it, never from a reserved group, with its own item's placeholders filled in, and its field
/// must hold something. A literal is never filled in. A refusal names each variable and its reference, never a value.
/// </remarks>
public static class EnvReferenceResolution
{
    /// <summary>What a run's references are called when they name more than one project, or an entry.</summary>
    public const string MixedProject = "several places";

    /// <summary>What a run's stage is called when its references name more than one.</summary>
    public const string MixedProfile = "mixed";

    /// <summary>Resolves every variable a run names.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="document">The variables the run names.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <param name="usesExpired">Whether an expired variable is released, its source saying since when, for a caller that shows a person that date first.</param>
    /// <param name="picked">The holder this one run takes a variable from where its project says none, or null.</param>
    /// <param name="isAsked">Whether this only asks about the set, so a value given as it is held stays unread and comes out empty.</param>
    /// <returns>The variables in the order the run names them, or why none of them.</returns>
    public static EnvResolved Resolve(Vault vault, EnvReferenceDocument document, TimeProvider clock, bool usesExpired = false, Func<EnvClash, EnvHolder?>? picked = null, bool isAsked = false)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(clock);

        var envs = document.Lines.Select(line => line.Reference).OfType<EnvReference>().ToList();
        var (project, profile) = Labels(document, envs);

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
        var records = ProjectRecordText.Parse(snapshot!.Records);
        var lookups = document.Lines.Select(line => line.Reference is EnvReference env ? ById(records, snapshot, env) : default).ToList();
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
                        set = EnvResolution.Resolve(snapshot!, env.Project, env.Profile, keysBySet[(env.Project, env.Profile)], now, usesExpired, picked, isAsked);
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
                    }

                    break;

                case EntryReference entry:
                    (value, why, var named, parts) = Read(vault, snapshot!.Entries, entry, now, usesExpired, isAsked);

                    if (named is not null)
                    {
                        source = new EnvSource(line.Name, named.Name, entry.Field) { Item = named.Uuid, Expired = named.ExpiredAt(now) };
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

        if (withheld && problems.Count == 0)
        {
            problems.Add(new EnvProblem(string.Empty, "a referenced stage cannot be used"));
        }

        if (problems.Count == 0 && !EnvNameRules.TryCheck(variables, out var names))
        {
            problems.Add(new EnvProblem(string.Empty, names));
        }

        return problems.Count > 0
            ? EnvResolved.Refused(project, EnvOutcome.Unusable, problems, profile).WithMissing(gaps).WithSettling(clashes, [])
            : EnvResolved.Released(project, variables, profile, sources, live, fills);
    }

    /// <summary>A file's project and profile, as a prompt shows them: the one each names, or that it names several.</summary>
    private static (string Project, string Profile) Labels(EnvReferenceDocument document, List<EnvReference> envs)
    {
        var projects = envs.Select(env => env.Project).Distinct(StringComparer.Ordinal).ToList();
        var profiles = envs.Select(env => env.Profile).Distinct(StringComparer.Ordinal).ToList();
        var project = projects.Count == 1 && envs.Count == document.Lines.Count(line => line.Reference is not null) ? projects[0] : MixedProject;
        return (project, profiles.Count == 1 ? profiles[0] : MixedProfile);
    }

    /// <summary>
    /// The variable a reference's ID names now; the reference as written when it has no ID, or no record in this vault knows its ID; and a
    /// refusal when a record knows the ID but its variable is gone, ambiguous or in another project, since falling back to the name could release another value than the one the ID was written for. An ID that names
    /// another variable than the one the reference's name still names is refused too, since a prompt shows the name.
    /// </summary>
    private static (EnvReference? Target, string? Refusal) ById(
        IReadOnlyList<ProjectRecord> records, EnvSnapshot snapshot, EnvReference env)
    {
        if (env.Id is not { } id)
        {
            return (env, null);
        }

        var found = Projects.ProjectRecords.Locate(records, snapshot.Entries, id, env.Project);

        switch (found.Kind)
        {
            case Projects.VariableLookupKind.Unknown:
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

        return (env with { Project = project, Key = key }, null);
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

            // The set holds only the keys the run names, so each problem is reported on the line naming its
            // key; a line whose key is sound is withheld with the rest of the run.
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
        Vault vault, IReadOnlyList<EnvEntry> entries, EntryReference reference, DateTimeOffset now, bool usesExpired, bool isAsked)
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

        if (!usesExpired && found.ExpiredAt(now) is { } expires)
        {
            return (null, "expired " + expires.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture), null, []);
        }

        string value;
        var type = CredentialFields.IsCustom(reference.Field) ? found.TypeOf(reference.Field) : FieldTypes.OfRequest(reference.Field, ItemKind.None, null, isProtected: false);
        var held = found.ValueOf(reference.Field);

        if (isAsked && !held.IsEmpty && !held.IsReference() && EnvResolution.IsGivenAsHeld(type, held))
        {
            return (string.Empty, null, found, []);
        }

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
            value = held.Text();
        }

        // A field that is itself a reference gives its source's value, under the source's type, never its own text.
        if (FieldReferences.IsReference(value))
        {
            if (vault.FollowReference(named, reference.Field) is not { } followed)
            {
                return (null, _stale, null, []);
            }

            if (isAsked && followed.Refusal is null && !followed.Held.IsEmpty && EnvResolution.IsGivenAsHeld(followed.Type, followed.Held))
            {
                return (string.Empty, null, found, []);
            }

            var through = EnvResolution.Through(followed, now, forEnvironment: true);

            return through.Value is not { } given ? (null, through.Refusal, null, [])
                : given.Length == 0 ? (null, $"has an empty {reference.Field}", null, [])
                : (given, null, found, through.Parts);
        }

        if (!FieldRelease.Reaches(type))
        {
            return (null, FieldRelease.Refusal(type), null, []);
        }

        IReadOnlyList<string> parts = [];

        if (KeePassPlaceholders.Holds(value))
        {
            if (vault.ReadSavedFill(named, reference.Field, value, out var fill) != SavedRead.Current || fill is null)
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
            if (!FieldRelease.TryGiveToEnvironment(type, reference.Field, value, now, out var given, out var refusal))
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
