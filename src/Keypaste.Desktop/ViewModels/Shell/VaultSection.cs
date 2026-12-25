using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>One open vault in the sidebar: its title, whether it is unfolded, and how many items each of its places holds; never a value.</summary>
internal sealed class VaultSection
{
    private readonly Dictionary<ItemPlace, int> _counts = [];
    private readonly Func<string?> _heldPath;

    // Weak, so a count never keeps a locked vault's copy alive.
    private WeakReference<Vault>? _counted;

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

    /// <summary>Whether its places show under it.</summary>
    internal bool IsExpanded { get; set; } = true;

    internal int CountOf(ItemPlace place) => _counts.GetValueOrDefault(place);

    /// <summary>How many items a search of the vault can find: every one, the project variables All items leaves out included.</summary>
    internal int SearchableCount { get; private set; }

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

    /// <summary>The projects another copy of the vault has other values for, as the last count read them; one may be deleted here.</summary>
    internal IReadOnlySet<string> WithOtherValues { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Whether the last count read the vault open now, or found it locked as it is now, so only an edit of it can have changed what it counted.</summary>
    internal bool CountsVaultOpenNow =>
        Session.Unlocked is { } vault
            ? _counted is not null && _counted.TryGetTarget(out var counted) && ReferenceEquals(counted, vault)
            : _counted is null;

    /// <summary>Counts each place from the vault's entries and projects, dropping each entry once counted; a locked vault counts nothing.</summary>
    internal void Count()
    {
        _counts.Clear();
        SearchableCount = 0;
        _counted = null;
        Projects = [];
        Folders = [];
        SmartGroups = [];

        using var read = Session.Read();

        if (read.Vault is not { } vault)
        {
            return;
        }

        try
        {
            var variables = EntriesViewModel.VariablesByItem(vault);

            foreach (var entry in vault.ReadEntries())
            {
                SearchableCount++;

                if (variables.ContainsKey((entry.Uuid!, EntryName.Of(entry))))
                {
                    continue;
                }

                var kind = EntryKinds.Of(entry);

                foreach (var place in ItemPlaces.InOrder.Where(place => ItemPlaces.Holds(place, kind)))
                {
                    _counts[place] = _counts.GetValueOrDefault(place) + 1;
                }
            }

            var projects = ProjectCatalog.Read(vault).Projects;
            _counts[ItemPlace.Environments] = projects.Count;
            var tagged = vault.ReadTags();
            _counts[ItemPlace.Favorites] = tagged.Count(item => Favorites.AreFavorite(item.Tags));
            _counts[ItemPlace.Shared] = tagged.Count(item => item.Tags.Contains(Core.Online.ShareReceipt.SharedTag, StringComparer.Ordinal));
            Projects = projects;
            WithOtherValues = OtherValues.Read(vault).Select(key => key.Project).ToHashSet(StringComparer.Ordinal);
            // As people read folders, as Finder and Explorer list them: case ignored and numbers in order, each folder before those in it.
            Folders = [.. VaultFolders.Read(vault).Order(Comparer<VaultFolder>.Create((left, right) => ComparePaths(left.GroupPath, right.GroupPath)))];
            var groups = vault.ReadSmartGroups();
            var items = Core.SmartGroups.ItemsOf(vault, groups.Any(Core.SmartGroups.Searches));
            var now = Session.Clock.GetLocalNow();
            SmartGroups = [.. groups.Select(group => (group, items.Count(item => Core.SmartGroups.Matches(group, item, now, Session.Clock.LocalTimeZone))))];
            _counted = new WeakReference<Vault>(vault);
        }
        catch (ObjectDisposedException)
        {
            _counts.Clear();
            SearchableCount = 0;
            Projects = null;
            WithOtherValues = new HashSet<string>(StringComparer.Ordinal);
            Folders = [];
            SmartGroups = [];
        }
    }
}
