using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>One open vault in the sidebar: its title, whether it is unfolded, and how many items each of its places holds; never a value.</summary>
internal sealed class VaultSection
{
    private IReadOnlyDictionary<ItemPlace, int> _counts = new Dictionary<ItemPlace, int>();
    private readonly Func<string?> _heldPath;

    // Weak, so a count never keeps a locked vault's copy alive.
    private WeakReference<Vault>? _counted;
    private long _countedAt;

    /// <param name="session">The vault's session.</param>
    /// <param name="heldPath">The file the open vaults know the session for while it is locked, or null.</param>
    internal VaultSection(AppVaultSession session, Func<string?>? heldPath = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        Session = session;
        _heldPath = heldPath ?? (() => null);
    }

    internal AppVaultSession Session { get; }

    private string? _knownPath;

    /// <summary>The vault's file name without its extension, scrubbed, kept through a lock; its path is a tooltip, never a heading.</summary>
    internal string Title => VaultPath.Length > 0 ? EntryNameSanitizer.Sanitize(Path.GetFileNameWithoutExtension(VaultPath)).Text : Strings.LockedVault;

    /// <summary>The vault's full path, for the tooltip, as last seen unlocked or as the open vaults hold it, since a locked session forgets it.</summary>
    internal string VaultPath => _knownPath = Session.VaultPath ?? _heldPath() ?? _knownPath ?? string.Empty;

    internal bool IsLocked => !Session.IsUnlocked;

    /// <summary>Whether its file can be written, as it last answered; a locked vault has not been asked.</summary>
    internal bool CanChange => Session.Changes.Allowed;

    /// <summary>Whether its places show under it.</summary>
    internal bool IsExpanded { get; set; } = true;

    internal int CountOf(ItemPlace place) => _counts.GetValueOrDefault(place);

    /// <summary>How many items a search of the vault can find: every one, the project variables All items leaves out included.</summary>
    internal int SearchableCount { get; private set; }

    /// <summary>The vault's folders as people read them, as Finder and Explorer list them: case ignored and numbers in order, each folder before those in it.</summary>
    internal static IReadOnlyList<VaultFolder> FoldersOf(Vault vault) =>
        [.. VaultFolders.Read(vault).Order(Comparer<VaultFolder>.Create((left, right) => ComparePaths(left.GroupPath, right.GroupPath)))];

    // Two group paths name by name, so a folder's own folders follow it before the next folder.
    private static int ComparePaths(string left, string right)
    {
        var (leftNames, rightNames) = (left.Split('/'), right.Split('/'));

        for (var index = 0; index < Math.Min(leftNames.Length, rightNames.Length); index++)
        {
            var compared = TableSorting.CompareText(leftNames[index], rightNames[index]);

            if (compared != 0)
            {
                return compared;
            }
        }

        return leftNames.Length != rightNames.Length ? leftNames.Length.CompareTo(rightNames.Length) : string.CompareOrdinal(left, right);
    }

    /// <summary>The vault's folders as the last count read them, none while it is locked.</summary>
    internal IReadOnlyList<VaultFolder> Folders { get; private set; } = [];

    /// <summary>The vault's smart groups with how many items each lists, as the last count read them, none while it is locked.</summary>
    internal IReadOnlyList<(SmartGroup Group, int Count)> SmartGroups { get; private set; } = [];

    /// <summary>The vault's projects as the last count read them, none while it is locked, or null when it locked as it was read.</summary>
    internal IReadOnlyList<ProjectListing>? Projects { get; private set; } = [];

    /// <summary>Whether the last count read the vault open now, or found it locked as it is now, so only an edit of it can have changed what it counted.</summary>
    internal bool CountsVaultOpenNow =>
        Session.Unlocked is { } vault
            ? _counted is not null && _counted.TryGetTarget(out var counted) && ReferenceEquals(counted, vault)
            : _counted is null;

    // A saved search can ask for what changed today or expires soon, so its count is never an earlier one.
    private bool StillHolds => Session.Unlocked is { } vault && CountsVaultOpenNow && SmartGroups.Count == 0 && vault.ChangeNumber == _countedAt;

    /// <summary>What one count read of a vault, with no item kept.</summary>
    internal sealed record Counted(
        IReadOnlyDictionary<ItemPlace, int> Places,
        int Searchable,
        IReadOnlyList<ProjectListing> Projects,
        IReadOnlyList<VaultFolder> Folders,
        IReadOnlyList<(SmartGroup Group, int Count)> SmartGroups);

    /// <summary>Counts each place from the vault's items and projects, dropping each item once counted, unless nothing in the vault changed since the last count; a locked vault counts nothing.</summary>
    /// <param name="ahead">What a write counted off the window's thread as it ended, taken only while the vault is still as it was read.</param>
    internal void Count(ReadAhead<Counted>? ahead = null)
    {
        if (StillHolds)
        {
            return;
        }

        _counted = null;
        Take(new Counted(new Dictionary<ItemPlace, int>(), 0, [], [], []));

        using var read = Session.Read();

        if (read.Vault is not { } vault)
        {
            return;
        }

        try
        {
            // Before the reading, so a change that lands while it runs is counted next time.
            var changes = vault.ChangeNumber;
            Take(ahead?.For(vault) ?? Read(vault, Session.Clock));
            _countedAt = changes;
            _counted = new WeakReference<Vault>(vault);
        }
        catch (ObjectDisposedException)
        {
            Projects = null;
        }
    }

    private void Take(Counted counted) =>
        (_counts, SearchableCount, Projects, Folders, SmartGroups) = (counted.Places, counted.Searchable, counted.Projects, counted.Folders, counted.SmartGroups);

    /// <summary>Counts a vault, on any thread.</summary>
    internal static Counted Read(Vault vault, TimeProvider clock)
    {
        Dictionary<ItemPlace, int> counts = [];
        var items = vault.ReadItems(seesTypes: true);

        foreach (var (kind, held) in items.Where(item => item.Variable is null).CountBy(item => EntryKinds.Of(item.Kind)))
        {
            foreach (var place in ItemPlaces.InOrder.Where(place => ItemPlaces.Holds(place, kind)))
            {
                counts[place] = counts.GetValueOrDefault(place) + held;
            }
        }

        var projects = ProjectCatalog.Read(items.Select(item => new EntryTags(item.Name, item.Tags))).Projects;
        counts[ItemPlace.Environments] = projects.Count;
        counts[ItemPlace.Favorites] = items.Count(item => Favorites.AreFavorite(item.Tags));
        counts[ItemPlace.Shared] = items.Count(item => item.Tags.Contains(Core.Online.ShareReceipt.SharedTag, StringComparer.Ordinal));
        var groups = vault.ReadSmartGroups();
        List<(SmartGroup, int)> searches = [];

        if (groups.Count > 0)
        {
            var searched = Core.SmartGroups.ItemsOf(vault, groups.Any(Core.SmartGroups.Searches));
            var now = clock.GetLocalNow();
            searches = [.. groups.Select(group => (group, searched.Count(item => Core.SmartGroups.Matches(group, item, now, clock.LocalTimeZone))))];
        }

        return new Counted(counts, items.Count, projects, FoldersOf(vault), searches);
    }
}
