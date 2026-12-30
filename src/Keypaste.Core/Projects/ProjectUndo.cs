using Keypaste.Core.Internal;

namespace Keypaste.Core.Projects;

/// <summary>Takes back one save of a project's table: every item, tag and mark it changed, exactly as they were, or nothing once any of them was changed since.</summary>
/// <remarks>It holds the changed items as they were, values included, so whoever offers it lets go of it with the offer and at a lock.</remarks>
public sealed class ProjectUndo
{
    private readonly string _project;
    private readonly IReadOnlyList<string> _keys;
    private IReadOnlyList<KeePassInterop.EditedItem> _items;
    private readonly HashSet<string> _environments;
    private readonly HashSet<string> _marked;
    private readonly HashSet<string> _leftMarked;

    // Where the save changed which items give a key its value, those that then did.
    private readonly Dictionary<(string Key, string Environment), string> _givers;

    private ProjectUndo(Vault vault, string project, IReadOnlyList<string> keys, IReadOnlyList<KeePassInterop.ItemFound> found, HashSet<string> environments, HashSet<string> marked, Dictionary<(string Key, string Environment), string> givers)
    {
        (_project, _keys, _environments, _marked) = (project, keys, environments, marked);
        _items = vault.EditedSince(found);
        _leftMarked = Marked(vault, project);
        var left = Givers(vault.ReadEnvSnapshot(), project);
        _givers = givers.Keys.Union(left.Keys).Where(at => givers.GetValueOrDefault(at) != left.GetValueOrDefault(at)).ToDictionary(at => at, at => left.GetValueOrDefault(at) ?? string.Empty);
    }

    /// <summary>Applies changes as <see cref="ProjectTableEdit.Apply"/> does.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="changes">The changes.</param>
    /// <returns>What takes them back, or null where they only add environments, which hold nothing to take back.</returns>
    /// <exception cref="VaultException">A name or value is refused, or an item is gone.</exception>
    public static ProjectUndo? Apply(Vault vault, string project, IReadOnlyList<ProjectTableChange> changes)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);

        if (changes.All(change => change.Kind == ProjectTableChangeKind.AddEnvironment))
        {
            ProjectTableEdit.Apply(vault, project, changes);
            return null;
        }

        var found = vault.FindItems();
        var snapshot = vault.ReadEnvSnapshot();
        HashSet<string> environments = [.. ProjectTableEdit.EnvironmentsOf(snapshot, project)];
        var marked = Marked(vault, project);
        List<string> keys = [.. changes.Select(change => change.Key).Where(key => key.Length > 0).Distinct(StringComparer.Ordinal)];
        var givers = Givers(snapshot, project);
        ProjectTableEdit.Apply(vault, project, changes);
        return new ProjectUndo(vault, project, keys, found, environments, marked, givers);
    }

    /// <summary>Takes what this computer now knows the items' fields by as what the save left, once the save had it confirm their types.</summary>
    /// <param name="vault">The open vault.</param>
    public void Confirmed(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        _items = vault.Retyped(_items);
    }

    /// <summary>Takes the save back, or changes nothing. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="changed">What was changed since the save: an item's or a key's name, empty for the project's environments; null when it was taken back.</param>
    /// <returns>Whether it was taken back.</returns>
    public bool TryApply(Vault vault, out string? changed)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var snapshot = vault.ReadEnvSnapshot();
        var givers = Givers(snapshot, _project);
        var environments = ProjectTableEdit.EnvironmentsOf(snapshot, _project);
        var marked = Marked(vault, _project);
        var remarked = _marked.Union(_leftMarked, StringComparer.Ordinal).Where(key => _marked.Contains(key) != _leftMarked.Contains(key)).ToList();

        changed = (_givers.Keys.All(at => environments.Contains(at.Environment)) ? null : string.Empty)
            ?? _givers.Where(giver => (givers.GetValueOrDefault(giver.Key) ?? string.Empty) != giver.Value).Select(giver => giver.Key.Key).FirstOrDefault()
            ?? remarked.Find(key => marked.Contains(key) != _leftMarked.Contains(key))
            ?? (vault.ChangedSince(_items) is { Name.Title: var title } ? Shown(title) : null);

        if (changed is not null)
        {
            return false;
        }

        // A project the save made keeps the environments it was given, as its page is still open.
        HashSet<string> staying = [.. environments.Where(environment => _environments.Count == 0 || _environments.Contains(environment))];
        vault.TakeBack(_items);
        remarked.ForEach(key => ProjectRecords.Mark(vault, _project, key, _marked.Contains(key)));
        ProjectTableEdit.KeepEnvironments(vault, _project, [], staying);
        return true;
    }

    // A key's item in a second environment is numbered, as "API_KEY (2)", which the table never shows.
    private string Shown(string title) =>
        EnvConvention.IsEnvironmentHolder(title) ? string.Empty : _keys.FirstOrDefault(key => title.StartsWith($"{key} (", StringComparison.Ordinal)) ?? title;

    private static HashSet<string> Marked(Vault vault, string project) => new(ProjectRecords.NotSecret(ProjectRecords.Read(vault), project), StringComparer.Ordinal);

    // The items each key's value comes from in each environment, so what the save took out never joins one that gives the key a value since.
    private static Dictionary<(string Key, string Environment), string> Givers(EnvSnapshot snapshot, string project) =>
        ProjectTableEdit.EnvironmentsOf(snapshot, project)
            .SelectMany(environment => EnvResolution.Members(snapshot, project, environment, out _, files: true).Select(member => (At: (member.Key, environment), member.Entry.Uuid)))
            .GroupBy(giver => giver.At, giver => giver.Uuid)
            .ToDictionary(key => key.Key, key => string.Join(' ', key.Order(StringComparer.Ordinal)));
}
