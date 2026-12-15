using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels;

/// <summary>What one of a vault's places, or the All kinds menu's kind, lists.</summary>
internal enum ItemPlace
{
    /// <summary>Every item.</summary>
    All = 0,

    /// <summary>Logins, and passwords kept on their own.</summary>
    Logins = 1,

    /// <summary>API keys and tokens.</summary>
    ApiKeys = 2,

    /// <summary>The vault's projects and their .env templates.</summary>
    Environments = 3,

    /// <summary>Notes with no password.</summary>
    Notes = 4,

    /// <summary>Servers' credentials.</summary>
    Servers = 5,

    /// <summary>Databases' credentials.</summary>
    Databases = 6,

    /// <summary>The vault's Trash.</summary>
    Trash = 7,

    /// <summary>Items tagged <see cref="ItemPlaces.FavoriteTag"/>.</summary>
    Favorites = 8,

    /// <summary>Payment cards.</summary>
    Cards = 9,

    /// <summary>Items of a kind no other place lists: identities, SSH keys and Wi-Fi networks.</summary>
    Other = 10,

    /// <summary>Items added from a share link, which carry <see cref="Core.Online.ShareReceipt.SharedTag"/>.</summary>
    Shared = 11,

    /// <summary>The items one of the vault's folders holds itself.</summary>
    Folder = 12,

    /// <summary>The items meeting one of the vault's smart groups.</summary>
    Smart = 13,
}

/// <summary>The words, icon and kinds of each place.</summary>
internal static class ItemPlaces
{
    /// <summary>The tag that makes an item a favorite, kept in the vault so it syncs and KeePassXC shows it.</summary>
    internal const string FavoriteTag = Favorites.Tag;

    /// <summary>A vault's places in sidebar order.</summary>
    internal static IReadOnlyList<ItemPlace> InOrder { get; } =
        [ItemPlace.All, ItemPlace.Logins, ItemPlace.ApiKeys, ItemPlace.Environments, ItemPlace.Cards, ItemPlace.Notes, ItemPlace.Servers, ItemPlace.Databases, ItemPlace.Other, ItemPlace.Trash];

    internal static string Title(ItemPlace place) => place switch
    {
        ItemPlace.Logins => Strings.Logins,
        ItemPlace.ApiKeys => Strings.ApiKeys,
        ItemPlace.Environments => Strings.Projects,
        ItemPlace.Cards => Strings.Cards,
        ItemPlace.Notes => Strings.Notes,
        ItemPlace.Servers => Strings.ServerPlace,
        ItemPlace.Databases => Strings.DatabasePlace,
        ItemPlace.Other => Strings.OtherPlace,
        ItemPlace.Trash => Strings.Trash,
        ItemPlace.Favorites => Strings.Favorites,
        ItemPlace.Shared => Strings.SharedWithMe,
        _ => Strings.AllItems,
    };

    internal static string Icon(ItemPlace place) => place switch
    {
        ItemPlace.Logins => "globe",
        ItemPlace.ApiKeys => "key",
        ItemPlace.Environments => "braces",
        ItemPlace.Cards => "credit-card",
        ItemPlace.Notes => "file-text",
        ItemPlace.Servers => "server",
        ItemPlace.Databases => "database",
        ItemPlace.Other => "ellipsis",
        ItemPlace.Trash => "trash",
        ItemPlace.Favorites => "star",
        ItemPlace.Shared => "users",
        _ => "layers",
    };

    /// <summary>Whether the sidebar lists the place while it holds nothing: the kinds of item a vault may not have stay out until it has one.</summary>
    internal static bool ShownEmpty(ItemPlace place) => place is ItemPlace.All or ItemPlace.Logins or ItemPlace.Environments or ItemPlace.Trash;

    /// <summary>Whether an item of <paramref name="kind"/> is listed in <paramref name="place"/>.</summary>
    internal static bool Holds(ItemPlace place, EntryKind kind) => place switch
    {
        ItemPlace.All => true,
        ItemPlace.Logins => kind is EntryKind.Login or EntryKind.None,
        ItemPlace.ApiKeys => kind == EntryKind.ApiKey,
        ItemPlace.Cards => kind == EntryKind.Card,
        ItemPlace.Notes => kind == EntryKind.Note,
        ItemPlace.Servers => kind == EntryKind.Server,
        ItemPlace.Databases => kind == EntryKind.Database,
        ItemPlace.Other => kind is EntryKind.Identity or EntryKind.SshKey or EntryKind.Wifi,
        _ => false,
    };

    /// <summary>The template a place holds one kind of, which its "+" opens; null for a place of every kind or of none New item makes.</summary>
    internal static ItemTemplate? TemplateOf(ItemPlace place) => place switch
    {
        ItemPlace.Logins => ItemTemplate.Login,
        ItemPlace.ApiKeys => ItemTemplate.ApiKey,
        ItemPlace.Cards => ItemTemplate.Card,
        ItemPlace.Notes => ItemTemplate.Note,
        ItemPlace.Servers => ItemTemplate.Server,
        ItemPlace.Databases => ItemTemplate.Database,
        _ => null,
    };
}

/// <summary>The local account and the vaults it holds: before accounts that sync, the one on this computer.</summary>
/// <param name="Title">On this Mac, or On this PC.</param>
/// <param name="Vaults">The vaults open in the app, the one in view first.</param>
internal sealed record AccountSection(string Title, IReadOnlyList<VaultSection> Vaults)
{
    /// <summary>What the local account is called on this platform.</summary>
    internal static string LocalTitle => OperatingSystem.IsMacOS() ? Strings.OnThisMac : Strings.OnThisPc;
}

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

    /// <summary>Counts each place from the vault's entries and projects, dropping each entry once counted; a locked vault counts nothing.</summary>
    internal void Count()
    {
        _counts.Clear();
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
            var tags = EntriesViewModel.TagsByName(vault);

            foreach (var entry in vault.ReadEntries())
            {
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
            Folders = VaultFolders.Read(vault);
            var items = Core.SmartGroups.ItemsOf(vault);
            var now = Session.Clock.GetLocalNow();
            SmartGroups = [.. vault.ReadSmartGroups().Select(group => (group, items.Count(item => Core.SmartGroups.Matches(group, item, now, Session.Clock.LocalTimeZone))))];
            _counted = new WeakReference<Vault>(vault);
        }
        catch (ObjectDisposedException)
        {
            _counts.Clear();
            Projects = null;
            Folders = [];
            SmartGroups = [];
        }
    }
}

/// <summary>A row of the sidebar that goes somewhere: one of the vault in view's places, or Favorites or Shared with me across the open vaults.</summary>
/// <param name="Vault">The vault whose place it is, or null for Favorites and Shared with me.</param>
/// <param name="Place">What it lists.</param>
/// <param name="Count">The number at its right, or empty.</param>
internal sealed record PlaceRow(VaultSection? Vault, ItemPlace Place, string Count)
{
    internal string Title => ItemPlaces.Title(Place);

    internal string Icon => ItemPlaces.Icon(Place);

    /// <summary>Whether it is drawn at the sidebar's top level rather than under a vault.</summary>
    internal bool IsTop => Vault is null;

    /// <summary>The row's automation id, which no language changes: Place&lt;place&gt; under a vault, All&lt;place&gt; above them.</summary>
    internal string AutomationId => $"{(IsTop ? "All" : "Place")}{Place}";

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => Count.Length > 0 ? $"{Title}, {Count}" : Title;
}

/// <summary>One of a vault's folders under its kinds: a group, one level deep, a nested one named by its path.</summary>
/// <param name="Vault">The vault the folder is in.</param>
/// <param name="GroupPath">The group's path in the file.</param>
/// <param name="Name">What it is called, such as "Work / AWS".</param>
/// <param name="Count">How many items it holds itself, or empty.</param>
internal sealed record FolderRow(VaultSection Vault, string GroupPath, string Name, string Count)
{
    internal string Title => Name;

    internal static string AutomationId => "Folder";

    public override string ToString() => Count.Length > 0 ? $"{Name}, {Count}" : Name;
}

/// <summary>A group's label in the sidebar: Projects, which opens the Projects place, or Folders, which only names the folders under it.</summary>
/// <param name="Place">What it heads: <see cref="ItemPlace.Environments"/> or <see cref="ItemPlace.Folder"/>.</param>
internal sealed record SectionRow(ItemPlace Place)
{
    internal string Title => Place == ItemPlace.Environments ? Strings.Projects : Strings.Folders;

    internal string Icon => Place == ItemPlace.Environments ? "box" : "folder";

    /// <summary>Whether choosing it goes somewhere: Projects lists the vault's projects; Folders is a label.</summary>
    internal bool IsPlace => Place == ItemPlace.Environments;

    internal string AutomationId => Place == ItemPlace.Environments ? "PlaceEnvironments" : "Folders";

    public override string ToString() => Title;
}

/// <summary>One of a vault's smart groups: a saved rule listing what meets it.</summary>
/// <param name="Vault">The vault keeping it, whose items it lists.</param>
/// <param name="Group">The rule.</param>
/// <param name="Count">How many items meet it, or empty.</param>
/// <param name="ShowsVault">Whether the row names its vault, as it does while several are open.</param>
internal sealed record SmartGroupRow(VaultSection Vault, SmartGroup Group, string Count, bool ShowsVault)
{
    internal string Title => EntryNameSanitizer.Sanitize(Group.Name).Text;

    /// <summary>Its vault's title, muted after its name while several vaults are open; otherwise empty.</summary>
    internal string VaultName => ShowsVault ? Vault.Title : string.Empty;

    internal string Icon => Group.Conditions is [{ Rule: SmartRule.TagIs }] ? "tag" : "folder-search";

    internal static string AutomationId => "SmartGroup";

    internal bool ShowsVaultName => VaultName.Length > 0;

    public override string ToString() => string.Join(", ", new[] { Title, VaultName, Count }.Where(part => part.Length > 0));
}

/// <summary>A vault as the sidebar's heading and the vault menu name it: its title, whether it is locked, and its count.</summary>
/// <param name="Vault">The vault.</param>
/// <param name="IsExpanded">Whether its places show.</param>
/// <param name="IsLocked">Whether it is locked, which hides its places.</param>
/// <param name="SaveMark">"merging" while another program's save is merged, "unsaved" while its file lacks a change made here, or empty.</param>
internal sealed record VaultRow(VaultSection Vault, bool IsExpanded, bool IsLocked, string SaveMark = "")
{
    internal bool HasSaveMark => SaveMark.Length > 0;

    internal string Title => Vault.Title;

    /// <summary>Whether its chevron shows: a locked vault has no places to fold.</summary>
    internal bool IsExpandable => !IsLocked;

    internal string Chevron => IsExpanded ? "chevron-down" : "chevron-right";

    internal string FoldLabel => $"{(IsExpanded ? "Hide" : "Show")} {Title}'s places";

    /// <summary>What the vault menu says at the row's end: its count and that it is unlocked, or that it is locked.</summary>
    internal string State => IsLocked ? Strings.Locked.ToLowerInvariant() : $"{Vault.CountOf(ItemPlace.All).ToString(CultureInfo.InvariantCulture)} · {Strings.Unlocked.ToLowerInvariant()}";

    /// <summary>Whether it is the vault in view, which the vault menu ticks; set by the shell.</summary>
    internal bool IsInView { get; init; }

    public override string ToString() => string.Join(", ", new[] { Title, IsLocked ? "locked" : string.Empty, SaveMark }.Where(part => part.Length > 0));
}

