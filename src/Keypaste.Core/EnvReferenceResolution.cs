using System.Globalization;
using Keypaste.Core.Approval;

namespace Keypaste.Core;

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
    /// <returns>The variables in the file's order, or why none of them.</returns>
    public static EnvResolved Resolve(Vault vault, EnvReferenceDocument document, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(clock);

        var envs = document.Lines.Select(line => line.Reference).OfType<EnvReference>().ToList();
        var projects = envs.Select(env => env.Project).Distinct(StringComparer.Ordinal).ToList();
        var profiles = envs.Select(env => env.Profile).Distinct(StringComparer.Ordinal).ToList();
        var project = projects.Count == 1 && envs.Count == document.Lines.Count(line => line.Reference is not null) ? projects[0] : MixedProject;
        var profile = profiles.Count == 1 ? profiles[0] : MixedProfile;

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

        var now = clock.GetUtcNow();
        var sets = new Dictionary<(string Project, string Profile), EnvResolved>();
        var keysBySet = envs.GroupBy(env => (env.Project, env.Profile)).ToDictionary(
            group => group.Key,
            group => (IReadOnlyList<string>)[.. group.Select(env => env.Key).Distinct(StringComparer.Ordinal)]);
        List<EnvVariable> variables = [];
        List<EnvSource> sources = [];
        List<EnvVariable> fills = [];
        List<EnvProblem> problems = [];
        var withheld = false;
        var live = false;

        foreach (var line in document.Lines)
        {
            string? value;
            string? why;
            EnvSource? source = null;
            IReadOnlyList<string> parts = [];

            switch (line.Reference)
            {
                case EnvReference env:
                    if (!sets.TryGetValue((env.Project, env.Profile), out var set))
                    {
                        set = EnvResolution.Resolve(snapshot!, env.Project, env.Profile, keysBySet[(env.Project, env.Profile)], now);
                        sets[(env.Project, env.Profile)] = set;
                    }

                    (value, why) = Pick(set, env);
                    parts = [.. PartsOf(set, env.Key)];
                    live |= set.RequiresLiveApproval;

                    if (set.Sources.FirstOrDefault(candidate => string.Equals(candidate.Key, env.Key, StringComparison.Ordinal)) is { } origin)
                    {
                        source = origin with { Key = line.Name };
                    }

                    break;

                case EntryReference entry:
                    (value, why, var named, parts) = Read(vault, snapshot!.Entries, entry, now);

                    if (named is not null)
                    {
                        source = new EnvSource(line.Name, named.Name, entry.Field);
                        live |= EnvResolution.RequiresLiveApproval(named);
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
                variables.Add(new EnvVariable(line.Name, value!));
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
            ? EnvResolved.Refused(project, EnvOutcome.Unusable, problems, profile)
            : EnvResolved.Released(project, variables, profile, sources, live, fills);
    }

    /// <summary>What a file makes of a set released for its references: each value under the file's name for it, and each literal.</summary>
    /// <param name="document">A file whose references all name <paramref name="released"/>'s project and profile.</param>
    /// <param name="released">The set an owner released for the file's keys.</param>
    /// <returns>The file's variables in its order, or why none of them; a refused set is returned as it came.</returns>
    /// <remarks>For <c>keypaste run --session</c>, where the owner resolves keys and only the runner knows the file.</remarks>
    public static EnvResolved Apply(EnvReferenceDocument document, EnvResolved released)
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

        foreach (var line in document.Lines)
        {
            if (line.Reference is null)
            {
                variables.Add(new EnvVariable(line.Name, line.Literal ?? string.Empty));
            }
            else if (line.Reference is EnvReference env
                && string.Equals(env.Project, released.Project, StringComparison.Ordinal)
                && string.Equals(env.Profile, released.Profile, StringComparison.Ordinal)
                && released.Variables.FirstOrDefault(variable => string.Equals(variable.Key, env.Key, StringComparison.Ordinal)) is { } found)
            {
                variables.Add(new EnvVariable(line.Name, found.Value));
                fills.AddRange(PartsOf(released, env.Key).Select(part => new EnvVariable(line.Name, part)));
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
            : EnvResolved.Released(released.Project, variables, released.Profile, fills: fills);
    }

    private const string _missing = "is not in this stage's set";

    private const string _stale = "cannot be read: the vault no longer matches its file";

    /// <summary>Each text a placeholder filled into one variable of a set.</summary>
    private static IEnumerable<string> PartsOf(EnvResolved set, string key) =>
        set.Fills.Where(fill => string.Equals(fill.Key, key, StringComparison.Ordinal)).Select(fill => fill.Value);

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
            var own = set.Problems.Where(problem => string.Equals(problem.Key, env.Key, StringComparison.Ordinal)).ToList();

            if (own.Count == 0)
            {
                return (null, null);
            }

            return (null, own is [{ Reason: _missing }]
                ? $"{env.Key} {_missing}"
                : $"'{env.Project}/{env.Profile}' cannot be used: " +
                  string.Join("; ", own.Select(problem => $"{problem.Key} {problem.Reason}")));
        }

        return set.Variables.FirstOrDefault(variable => string.Equals(variable.Key, env.Key, StringComparison.Ordinal)) is { } found
            ? (found.Value, null)
            : (null, $"{env.Key} {_missing}");
    }

    /// <summary>An entry reference's value with its item's placeholders filled in, its entry and each text filled in; or why it cannot be released.</summary>
    private static (string? Value, string? Why, EnvEntry? Entry, IReadOnlyList<string> Parts) Read(
        Vault vault, IReadOnlyList<EnvEntry> entries, EntryReference reference, DateTimeOffset now)
    {
        if (ReservedGroups.IsReserved(reference.Entry.GroupPath))
        {
            return (null, "is in a group keypaste keeps for itself", null, []);
        }

        var matches = entries.Where(entry => entry.Name == reference.Entry).ToList();

        if (matches.Count != 1)
        {
            return (null, matches.Count == 0 ? "names no item" : "names more than one item", null, []);
        }

        var found = matches[0].Entry;

        if (found.Expires is { } expires && expires <= now)
        {
            return (null, "expired " + expires.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture), null, []);
        }

        string value;

        if (CredentialFields.IsCustom(reference.Field))
        {
            // Read under the same saved-state check, so a file changed since the entries were read releases nothing.
            var state = vault.ReadSavedField(reference.Entry, reference.Field, out var custom);

            if (state != SavedRead.Current)
            {
                return (null, _stale, null, []);
            }

            value = custom ?? string.Empty;
        }
        else
        {
            value = reference.Field switch
            {
                "username" => found.Username,
                "url" => found.Url,
                "notes" => found.Notes,
                _ => found.Password,
            };
        }

        IReadOnlyList<string> parts = [];

        if (KeePassPlaceholders.Holds(value))
        {
            if (vault.ReadSavedFill(reference.Entry, value, out var fill) != SavedRead.Current || fill is null)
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

        return value.Length == 0 ? (null, $"has an empty {reference.Field}", null, []) : (value, null, matches[0], parts);
    }
}
