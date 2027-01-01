using Keypaste.Core.Internal;

namespace Keypaste.Core.Projects;

/// <summary>Takes back one save of a project's table: every item, tag and mark it changed, exactly as they were, or nothing once any of them was changed since.</summary>
/// <remarks>It holds the changed items as they were, values included, so whoever offers it lets go of it with the offer and at a lock.</remarks>
public sealed class ProjectUndo
{
    private readonly string _project;
    private readonly IReadOnlyList<string> _keys;
    private IReadOnlyList<KeePassInterop.EditedItem> _items;

    // The environments the save made that end with it, and those of them whose ID was there before it.
    private readonly IReadOnlyList<string> _made;
    private readonly HashSet<string> _placed;
    private readonly HashSet<string> _marked;
    private readonly HashSet<string> _leftMarked;

    // Where the save changed which items give a key its value, those that then did.
    private readonly Dictionary<(string Key, string Environment), string> _givers;

    private readonly EntryName? _beyond;

    private ProjectUndo(Vault vault, string project, IReadOnlyList<string> keys, KeePassInterop.ItemsFound found, IReadOnlyList<string> made, HashSet<string> placed, HashSet<string> marked, Dictionary<(string Key, string Environment), string> givers, EnvSnapshot after)
    {
        (_project, _keys, _made, _placed, _marked) = (project, keys, made, placed, marked);
        _items = vault.EditedSince(found, out _beyond);
        _leftMarked = Marked(vault, project);
        var left = Givers(after, project);
        _givers = givers.Keys.Union(left.Keys).Where(at => givers.GetValueOrDefault(at) != left.GetValueOrDefault(at)).ToDictionary(at => at, at => left.GetValueOrDefault(at) ?? string.Empty);
    }

    /// <summary>Applies changes as <see cref="ProjectTableEdit.Apply(Vault, string, IReadOnlyList{ProjectTableChange})"/> does.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="changes">The changes.</param>
    /// <returns>What takes them back.</returns>
    /// <exception cref="VaultException">A name or value is refused, or an item is gone.</exception>
    public static ProjectUndo Apply(Vault vault, string project, IReadOnlyList<ProjectTableChange> changes)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);

        return Apply(new ProjectInEdit(vault, project), changes);
    }

    /// <summary>
    /// Applies those of the changes whose cells still hold what they did when the change was made (<see cref="ProjectTableEdit.ChangedSince"/>), from one reading of the project for both.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="changes">The changes, each with a value still to compose.</param>
    /// <param name="shape">What a change is, its value left out.</param>
    /// <param name="compose">The whole change, asked only of one that is written.</param>
    /// <param name="left">The cells of every change that was not written, as one of them holds something else now.</param>
    /// <typeparam name="T">What holds a change.</typeparam>
    /// <returns>What takes them back, or null when none was written.</returns>
    /// <exception cref="VaultException">A name or value is refused, or an item is gone.</exception>
    public static ProjectUndo? ApplyUnchanged<T>(Vault vault, string project, IReadOnlyList<T> changes, Func<T, ProjectTableChange> shape, Func<T, ProjectTableChange> compose, out IReadOnlyList<ProjectHeld> left)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(compose);

        ProjectInEdit reading = new(vault, project);
        var changed = ProjectTableEdit.ChangedSince(reading, changes.SelectMany(change => shape(change).Held)).ToHashSet();
        var waits = changes.ToLookup(change => shape(change).Held.Any(changed.Contains));
        left = [.. waits[true].SelectMany(change => shape(change).Held)];
        return waits[false].Any() ? Apply(reading, [.. waits[false].Select(compose)]) : null;
    }

    private static ProjectUndo Apply(ProjectInEdit reading, IReadOnlyList<ProjectTableChange> changes)
    {
        var (vault, project) = (reading.Vault, reading.Project);
        var found = vault.FindItems(project, changes.Select(change => change.Login?.Item.Uuid).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase));
        var snapshot = reading.Now;
        var environments = ProjectTableEdit.EnvironmentsOf(snapshot, project);
        ProjectPlaces places = new(ProjectRecordText.Parse(snapshot.Records));
        var marked = Marked(vault, project);
        List<string> keys = [.. changes.Select(change => change.Key).Where(key => key.Length > 0).Distinct(StringComparer.Ordinal)];
        var givers = Givers(snapshot, project);
        ProjectTableEdit.Apply(reading, changes);
        var after = reading.Now;
        List<string> made =
        [
            .. ProjectTableEdit.EnvironmentsOf(after, project)
                .Except([.. environments, .. changes.Where(change => change.Starts).Select(change => change.Environment!)], StringComparer.Ordinal),
        ];
        return new ProjectUndo(vault, project, keys, found, made, [.. made.Where(environment => ProjectCellVersion.PlaceOf(places, project, environment) is not null)], marked, givers, after);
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

        var snapshot = vault.ReadEnvSnapshot(_project);
        var givers = Givers(snapshot, _project);
        var environments = ProjectTableEdit.EnvironmentsOf(snapshot, _project);
        var marked = Marked(vault, _project);
        var remarked = _marked.Union(_leftMarked, StringComparer.Ordinal).Where(key => _marked.Contains(key) != _leftMarked.Contains(key)).ToList();

        var ending = _made.Where(environments.Contains).ToList();
        var made = _items.Select(item => item.Name.Uuid).ToHashSet(StringComparer.OrdinalIgnoreCase);

        changed = (_givers.Keys.All(at => environments.Contains(at.Environment)) ? null : string.Empty)
            ?? _givers.Where(giver => (givers.GetValueOrDefault(giver.Key) ?? string.Empty) != giver.Value).Select(giver => giver.Key.Key).FirstOrDefault()
            ?? (ending.Exists(environment => snapshot.Entries.Any(entry => entry.IsTaggedInto(_project, environment) && !made.Contains(entry.Uuid))) ? string.Empty : null)
            ?? remarked.Find(key => marked.Contains(key) != _leftMarked.Contains(key))
            ?? (vault.ChangedSince(_items) is { Name.Title: var title } ? Shown(title) : null)
            ?? (_beyond is { Title: var beyond } ? Shown(beyond) : null);

        if (changed is not null)
        {
            return false;
        }

        ending.FindAll(environment => !_placed.Contains(environment)).ForEach(environment => ProjectRecords.Delete(vault, _project, environment));
        vault.TakeBack(_items);
        remarked.ForEach(key => ProjectRecords.Mark(vault, _project, key, _marked.Contains(key)));
        ProjectTableEdit.KeepEnvironments(new ProjectInEdit(vault, _project), [], [.. environments.Except(ending, StringComparer.Ordinal)]);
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
