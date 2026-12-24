namespace Keypaste.Core;

/// <summary>One environment of a project, as a listing shows it.</summary>
/// <param name="Name">The environment's name.</param>
/// <param name="IsProtected">Whether every release through a session is asked about live (<see cref="EnvProfileNames.IsProtected"/>).</param>
/// <param name="Members">The entries whose own tag puts them in it, in ordinal order of path.</param>
public sealed record ProjectEnvironment(string Name, bool IsProtected, IReadOnlyList<EntryName> Members)
{
    /// <summary>Each item of <see cref="Members"/> with its UUID, for a person's screen, so two of one name are both listed and each is reached as itself.</summary>
    public IReadOnlyList<EntryName> Items { get; init; } = Members;
}

/// <summary>One project: the entries tagged for it.</summary>
/// <param name="Name">The project's name.</param>
/// <param name="Environments">Its environments, <c>dev</c> first and protected ones last.</param>
public sealed record ProjectListing(string Name, IReadOnlyList<ProjectEnvironment> Environments);

/// <summary>A tag that starts like a project tag and is ignored.</summary>
/// <param name="Entry">The entry carrying it.</param>
/// <param name="Tag">The tag.</param>
/// <param name="Problem">Why it adds the entry to no project.</param>
/// <param name="Protects">Whether it still makes the entry's releases ask live (<see cref="ProjectTag.Protects"/>).</param>
public sealed record ProjectTagProblem(EntryName Entry, string Tag, string Problem, bool Protects);

/// <summary>One environment an entry's own tags put it in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
public sealed record ProjectMembership(string Project, string Environment)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Project}/{Environment}";

    /// <summary>How a screen showing <paramref name="openProject"/> names this environment: by its own name when it is that project's, else as <c>project/environment</c>.</summary>
    /// <param name="openProject">The project on screen.</param>
    /// <returns>The name, sanitized for display.</returns>
    public string ShownFrom(string openProject)
    {
        ArgumentNullException.ThrowIfNull(openProject);

        return string.Equals(Project, openProject, StringComparison.Ordinal)
            ? EntryNameSanitizer.Sanitize(Environment).Text
            : EntryNameSanitizer.SanitizePath(ToString()).Text;
    }
}

/// <summary>
/// Every project in a vault, from its entries' own project tags; no group makes a project.
/// </summary>
/// <remarks>
/// Only an entry's own tags count; a group's tags are never read. Entries in the recycle bin and in
/// keypaste's own groups belong to no project. What this lists is membership, not variables: which
/// fields of a member leave for a child is <see cref="EnvResolution"/>'s.
/// </remarks>
public sealed class ProjectCatalog
{
    private readonly Dictionary<EntryName, List<(ProjectMembership Membership, string? Item)>> _memberships = [];

    private ProjectCatalog(IReadOnlyList<ProjectListing> projects, IReadOnlyList<ProjectTagProblem> problems)
    {
        Projects = projects;
        Problems = problems;

        foreach (var project in projects)
        {
            foreach (var environment in project.Environments)
            {
                foreach (var member in environment.Items)
                {
                    (_memberships.TryGetValue(member, out var found) ? found : _memberships[member] = []).Add((new ProjectMembership(project.Name, environment.Name), member.Uuid));
                }
            }
        }
    }

    /// <summary>The projects, in ordinal order of name.</summary>
    public IReadOnlyList<ProjectListing> Projects { get; }

    /// <summary>Each project's name, in <see cref="Projects"/> order.</summary>
    public IReadOnlyList<string> Names => [.. Projects.Select(project => project.Name)];

    /// <summary>Each stage of every project, in <see cref="Projects"/> order and each project's own.</summary>
    public IEnumerable<ProjectMembership> Stages =>
        Projects.SelectMany(project => project.Environments.Select(stage => new ProjectMembership(project.Name, stage.Name)));

    /// <summary>The project of this name.</summary>
    /// <param name="project">The project's exact name.</param>
    /// <returns>Its listing, or null when no item names it.</returns>
    public ProjectListing? Find(string project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return Projects.FirstOrDefault(listing => string.Equals(listing.Name, project, StringComparison.Ordinal));
    }

    /// <summary>One stage of a project.</summary>
    /// <param name="project">The project's exact name.</param>
    /// <param name="environment">The stage's exact name.</param>
    /// <returns>The stage, or null when the project has no such stage.</returns>
    public ProjectEnvironment? Find(string project, string environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        return Find(project)?.Environments.FirstOrDefault(listed => string.Equals(listed.Name, environment, StringComparison.Ordinal));
    }

    /// <summary>The malformed project tags, in ordinal order of entry path and tag.</summary>
    public IReadOnlyList<ProjectTagProblem> Problems { get; }

    /// <summary>Every environment an entry's own tags put it in, in the order <see cref="Projects"/> lists them.</summary>
    /// <param name="entry">The entry; with its UUID, that item's own alone when another shares its name.</param>
    /// <returns>Its environments; empty for an entry in none.</returns>
    public IReadOnlyList<ProjectMembership> EnvironmentsOf(EntryName entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return _memberships.TryGetValue(entry, out var found)
            ? [.. found.Where(held => entry.Uuid is null || string.Equals(held.Item, entry.Uuid, StringComparison.Ordinal)).Select(held => held.Membership).Distinct()]
            : [];
    }

    /// <summary>The environments an entry serves besides one, in the order <see cref="EnvironmentsOf"/> gives: what else a write to it changes.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="project">The project of the environment left out.</param>
    /// <param name="environment">The environment left out.</param>
    /// <returns>The other environments, of this project or another.</returns>
    public IReadOnlyList<ProjectMembership> AlsoIn(EntryName entry, string project, string environment)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(environment);

        return
        [
            .. EnvironmentsOf(entry).Where(membership => !(string.Equals(membership.Project, project, StringComparison.Ordinal)
                && string.Equals(membership.Environment, environment, StringComparison.Ordinal))),
        ];
    }

    /// <summary>
    /// Each project tag that puts an entry of an open vault in an environment, once each and in ordinal order, as
    /// <see cref="Read(Vault)"/> counts membership but read from the entries' tags alone, so no value is read.
    /// </summary>
    /// <param name="vault">The vault.</param>
    /// <returns>Tags such as <c>env:billing</c> and <c>env:billing:prod</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    public static IReadOnlyList<string> MemberTags(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return
        [
            .. vault.ReadTags()
                .Where(entry => !ReservedGroups.IsReserved(entry.Name.GroupPath))
                .SelectMany(entry => entry.Tags)
                .Where(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>Reads the projects an open vault holds.</summary>
    /// <param name="vault">The vault.</param>
    /// <returns>Its projects and the tags it ignored.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    public static ProjectCatalog Read(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return Read(vault.ReadEnvSnapshot());
    }

    /// <summary>Reads the projects one read of a vault holds.</summary>
    /// <param name="snapshot">The vault's entries, tags and group paths, read together.</param>
    /// <returns>Its projects and the tags it ignored.</returns>
    internal static ProjectCatalog Read(EnvSnapshot snapshot)
    {
        Dictionary<string, Dictionary<string, List<EntryName>>> tagged = new(StringComparer.Ordinal);
        List<ProjectTagProblem> problems = [];

        foreach (var entry in snapshot.Entries)
        {
            var name = entry.Name with { Uuid = entry.Uuid };

            if (ReservedGroups.IsReserved(name.GroupPath))
            {
                continue;
            }

            foreach (var tag in entry.ProjectTags)
            {
                if (tag.Kind == ProjectTagKind.Malformed)
                {
                    problems.Add(new ProjectTagProblem(name, tag.Tag, tag.Problem, tag.Protects));
                }
                else if (tag.Kind == ProjectTagKind.Member)
                {
                    var environments = tagged.TryGetValue(tag.Project!, out var found) ? found : tagged[tag.Project!] = new(StringComparer.Ordinal);
                    (environments.TryGetValue(tag.Environment!, out var members) ? members : environments[tag.Environment!] = []).Add(name);
                }
            }
        }

        var projects = tagged.Keys
            .Order(StringComparer.Ordinal)
            .Select(project => new ProjectListing(
                project,
                [
                    .. InStageOrder(tagged[project], environment => environment.Key)
                        .Select(environment => new ProjectEnvironment(
                            environment.Key,
                            EnvProfileNames.IsProtected(environment.Key),
                            [.. environment.Value.Distinct().Select(entry => entry with { Uuid = null }).OrderBy(entry => Path(entry), StringComparer.Ordinal)])
                        {
                            Items = [.. environment.Value.DistinctBy(entry => (entry, entry.Uuid)).OrderBy(entry => Path(entry), StringComparer.Ordinal)],
                        }),
                ]));

        return new ProjectCatalog(
            [.. projects],
            [.. problems.OrderBy(problem => Path(problem.Entry), StringComparer.Ordinal).ThenBy(problem => problem.Tag, StringComparer.Ordinal)]);
    }

    /// <summary>A project's stages as every listing orders them: <c>dev</c> first, protected ones last, the rest by name.</summary>
    internal static IEnumerable<T> InStageOrder<T>(IEnumerable<T> stages, Func<T, string> nameOf) =>
        stages
            .OrderBy(stage => !string.Equals(nameOf(stage), EnvProfileNames.Default, StringComparison.Ordinal))
            .ThenBy(stage => EnvProfileNames.IsProtected(nameOf(stage)))
            .ThenBy(nameOf, StringComparer.Ordinal);

    private static string Path(EntryName entry) => entry.GroupPath.Length == 0 ? entry.Title : entry.GroupPath + "/" + entry.Title;
}
