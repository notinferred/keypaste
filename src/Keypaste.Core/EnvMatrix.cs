namespace Keypaste.Core;

/// <summary>What one profile holds for one key.</summary>
public enum EnvCellState
{
    /// <summary>The key is there and would be released.</summary>
    Set = 0,

    /// <summary>Another profile has the key and this one does not.</summary>
    Missing = 1,

    /// <summary>The key is there and resolving the profile would refuse it.</summary>
    Unusable = 2,
}

/// <summary>One key in one profile. Holds no value.</summary>
/// <param name="Profile">The profile.</param>
/// <param name="State">What the profile holds for the key.</param>
/// <param name="SameValueAs">The other profiles holding an identical value, for a set key.</param>
public sealed record EnvCell(string Profile, EnvCellState State, IReadOnlyList<string> SameValueAs)
{
    /// <summary>Everything that makes it unusable, in the order found; empty otherwise.</summary>
    public IReadOnlyList<EnvProblem> Problems { get; init; } = [];

    /// <summary>Why it is unusable, in <see cref="EnvResolution"/>'s words, or null.</summary>
    public string? Problem => Problems.Count == 0 ? null : string.Join("; ", Problems.Select(problem => problem.Reason));

    /// <summary>The entries the key is released from in this profile; more than one is a clash nobody picked between.</summary>
    public IReadOnlyList<EntryName> Sources { get; init; } = [];

    /// <summary>Every item holding the key in this profile where more than one does, in the vault's order; empty otherwise.</summary>
    public IReadOnlyList<EnvHolder> Holders { get; init; } = [];

    /// <summary>Whether the person picked which of <see cref="Holders"/> answers, rather than their values being equal.</summary>
    public bool Picked { get; init; }

    /// <summary>Whether a run asks which of <see cref="Holders"/> answers (<see cref="EnvResolved.AsksWhichItem"/>), rather than refuse the key for its <see cref="Problems"/>.</summary>
    public bool AsksWhichItem { get; init; }

    /// <summary>For each of <see cref="Holders"/>, in its order, where its value came from, such as <c>supplied by claude-code; a model has seen it</c>, or empty.</summary>
    public IReadOnlyList<string> HolderOrigins { get; init; } = [];
}

/// <summary>One key across every profile of a project.</summary>
/// <param name="Key">The variable name.</param>
/// <param name="Cells">One cell per profile, in <see cref="EnvMatrix.Profiles"/> order.</param>
public sealed record EnvMatrixRow(string Key, IReadOnlyList<EnvCell> Cells);

/// <summary>
/// A project's keys against its profiles, for the Env profiles screen and <c>keypaste project diff</c>.
/// </summary>
/// <remarks>
/// Values are compared as they leave keypaste, their placeholders filled in, while it is built and
/// then dropped: no record here has a member that could hold one, so a matrix can be bound, logged or
/// printed without that question arising.
/// </remarks>
/// <param name="Project">The project.</param>
/// <param name="Profiles">Its environments, as <see cref="ProjectCatalog"/> orders them.</param>
/// <param name="Rows">One row per key any profile holds, ordinal by key.</param>
public sealed record EnvMatrix(string Project, IReadOnlyList<EnvProfileInfo> Profiles, IReadOnlyList<EnvMatrixRow> Rows)
{
    /// <summary>Builds the matrix from the open vault as it is now.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The matrix; empty when the project does not exist.</returns>
    public static EnvMatrix Build(Vault vault, string project, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(clock);

        var matrix = Build(vault.ReadEnvSnapshot(), project, clock.GetUtcNow());

        // Where each holder's value came from, so a pick among them shows an agent's value as such.
        return matrix with
        {
            Rows = [.. matrix.Rows.Select(row => row with
            {
                Cells = [.. row.Cells.Select(cell => cell.Holders.Count == 0 ? cell : cell with
                {
                    HolderOrigins = [.. cell.Holders.Select(holder => Approval.ValueChanges.SuppliedOrigin(vault, holder.Source.HeldBy, holder.Source.Field))],
                })],
            })],
        };
    }

    /// <summary>Builds the matrix from one read of a vault, so its profiles and their values come from the same state.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths, read together.</param>
    /// <param name="project">The project.</param>
    /// <param name="now">What expiry is judged against.</param>
    /// <returns>The matrix; empty when the project does not exist.</returns>
    internal static EnvMatrix Build(EnvSnapshot snapshot, string project, DateTimeOffset now)
    {
        List<EnvProfileInfo> profiles = ProjectCatalog.Read(snapshot).Find(project)?.Environments
            .Select(environment => new EnvProfileInfo(environment.Name, environment.IsProtected))
            .ToList() ?? [];

        var held = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var holders = new Dictionary<(string Profile, string Key), List<EntryName>>();
        var problems = new Dictionary<(string Profile, string Key), IReadOnlyList<EnvProblem>>();
        var several = new Dictionary<(string Profile, string Key), (IReadOnlyList<EnvHolder> Holders, bool Picked, bool Asks)>();

        foreach (var profile in profiles)
        {
            var resolved = EnvResolution.Resolve(snapshot, project, profile.Name, keys: null, now, toPerson: true, out var members);
            var values = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var member in members)
            {
                values[member.Key] = member.Value;

                if (!holders.TryGetValue((profile.Name, member.Key), out var entries))
                {
                    entries = [];
                    holders[(profile.Name, member.Key)] = entries;
                }

                entries.Add(member.Source.HeldBy);
            }

            foreach (var settled in resolved.Settled)
            {
                several[(profile.Name, settled.Key)] = ([settled.Chosen, .. settled.Others], settled.Picked, false);
            }

            foreach (var clash in resolved.Clashes)
            {
                several[(profile.Name, clash.Key)] = (clash.Holders, false, resolved.AsksWhichItem(clash.Name));
            }

            foreach (var problem in resolved.Problems.GroupBy(problem => problem.Key, StringComparer.Ordinal))
            {
                problems[(profile.Name, problem.Key)] = [.. problem];
            }

            held[profile.Name] = values;
        }

        var rows = held.Values
            .SelectMany(values => values.Keys)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(key => new EnvMatrixRow(key, [.. profiles.Select(profile => Cell(profile.Name, key))]))
            .ToList();

        return new EnvMatrix(project, profiles, rows);

        EnvCell Cell(string profile, string key)
        {
            if (!held[profile].TryGetValue(key, out var value))
            {
                return new EnvCell(profile, EnvCellState.Missing, []);
            }

            var sources = holders[(profile, key)];
            var (holding, picked, asks) = several.GetValueOrDefault((profile, key), ([], false, false));

            if (problems.TryGetValue((profile, key), out var problem))
            {
                return new EnvCell(profile, EnvCellState.Unusable, []) { Problems = problem, Sources = sources, Holders = holding, Picked = picked, AsksWhichItem = asks };
            }

            var same = profiles
                .Where(other => !string.Equals(other.Name, profile, StringComparison.Ordinal)
                    && !problems.ContainsKey((other.Name, key))
                    && held[other.Name].TryGetValue(key, out var otherValue)
                    && string.Equals(otherValue, value, StringComparison.Ordinal))
                .Select(other => other.Name)
                .ToList();

            return new EnvCell(profile, EnvCellState.Set, same) { Sources = sources, Holders = holding, Picked = picked };
        }
    }

    /// <summary>The row for one key, or null when no profile holds it.</summary>
    /// <param name="key">The variable name.</param>
    /// <returns>The row.</returns>
    public EnvMatrixRow? Row(string key) =>
        Rows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.Ordinal));
}
