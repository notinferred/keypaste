using System.Globalization;
using Keypaste.App.Resources;
using Keypaste.App.Session;
using Keypaste.Core;

namespace Keypaste.App.ViewModels;

/// <summary>The kinds the list header's switch shows within a place of every kind.</summary>
internal enum KindShown
{
    All = 0,
    Logins = 1,
    ApiKeys = 2,
    Other = 3,
}

/// <summary>One segment of the list header's switch of kinds.</summary>
internal sealed record KindChoice(KindShown Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One row of the list header's menu: a heading, a way to group or a sort, the one in force marked.</summary>
/// <param name="Name">What it says.</param>
/// <param name="Spoken">What a screen reader says, which names its state.</param>
/// <param name="Mark">The icon of the choice in force, or null.</param>
/// <param name="Command">What choosing it does, or null for a heading.</param>
/// <param name="Parameter">What the command is given.</param>
internal sealed record ListOrderChoice(string Name, string Spoken, string? Mark, System.Windows.Input.ICommand? Command, object? Parameter)
{
    internal bool IsChoice => Command is not null;
}

/// <summary>How Items' list is arranged: the switch of kinds, its sections and their folds, accounts on one site folded together, and the dot on items needing attention.</summary>
internal sealed partial class EntriesViewModel
{
    private KindShown _kindShown;
    private readonly List<RecommendationsViewModel> _attentionChecks = [];
    private Func<AppVaultSession, RecommendationsViewModel>? _securityChecks;

    // Filled as the rows are listed: each row drawn inside an unfolded same-site row.
    private readonly HashSet<EntryRow> _underSite = new(ReferenceEqualityComparer.Instance);

    // The section and same-site row the chosen item is in, open for as long as it is chosen, whatever the person folded.
    private string? _revealedSection;
    private string? _revealedSite;

    /// <summary>Accounts on one website, as one section folds them, before any fold is applied.</summary>
    private sealed record SiteFold(string Key, string Site, IReadOnlyList<EntryRow> Accounts);

    /// <summary>One section as arranged before any fold is applied: its rows and same-site folds in drawn order.</summary>
    private sealed record ArrangedSection(string Key, string Title, int Count, IReadOnlyList<object> Parts);

    /// <summary>The grouping and folds the person chose, the shell's so they outlive this screen.</summary>
    internal ListArrangement Arrangement { get; init; } = new();

    /// <summary>Security's check of a vault, whose findings the open item's pane and the list's dots show; the shell's.</summary>
    internal Func<AppVaultSession, RecommendationsViewModel>? SecurityChecks
    {
        get => _securityChecks;
        init
        {
            _securityChecks = value;
            FollowAttention();
        }
    }

    /// <summary>What the list is split into sections by.</summary>
    internal ListGrouping Grouping
    {
        get => Arrangement.Grouping;
        set
        {
            if (Arrangement.Grouping == value)
            {
                return;
            }

            Arrangement.Grouping = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ListedRows));
            OnPropertyChanged(nameof(OrderChoices));
        }
    }

    [RelayCommand]
    private void GroupBy(ListGrouping grouping) => Grouping = grouping;

    /// <summary>Whether the header shows the switch of kinds: only in a place of every kind, since one kind's place would switch nothing.</summary>
    internal bool ShowsKindSwitch => !IsSearching && Place is ItemPlace.All or ItemPlace.Favorites or ItemPlace.Shared or ItemPlace.Folder or ItemPlace.Smart;

    /// <summary>The switch's segments, in the language in force.</summary>
    public static IReadOnlyList<KindChoice> KindChoices =>
    [
        new(KindShown.All, Strings.All),
        new(KindShown.Logins, Strings.Logins),
        new(KindShown.ApiKeys, Strings.KeysKind),
        new(KindShown.Other, Strings.OtherPlace),
    ];

    /// <summary>The switch's segment in force; choosing one narrows the list to its kinds.</summary>
    internal KindChoice? SelectedKindChoice
    {
        get => KindChoices.Single(choice => choice.Kind == _kindShown);
        set
        {
            if (value is null || value.Kind == _kindShown)
            {
                return;
            }

            _kindShown = value.Kind;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ListEmptyNote));
            Filter();
            ClosePaneTheListHid();
        }
    }

    /// <summary>What the empty list says when the switch shows a kind the place lacks.</summary>
    private static string EmptyKindNote(KindShown shown) => shown switch
    {
        KindShown.Logins => Strings.NoLoginsHere,
        KindShown.ApiKeys => Strings.NoApiKeysHere,
        _ => Strings.NoOtherItemsHere,
    };

    private static bool Shows(KindShown shown, EntryKind kind) => shown switch
    {
        KindShown.Logins => ItemPlaces.Holds(ItemPlace.Logins, kind),
        KindShown.ApiKeys => kind == EntryKind.ApiKey,
        KindShown.Other => !ItemPlaces.Holds(ItemPlace.Logins, kind) && kind != EntryKind.ApiKey,
        _ => true,
    };

    /// <summary>The header menu's rows: Group by and its five ways, then Sort by and the sorts, the ones in force marked.</summary>
    internal IReadOnlyList<ListOrderChoice> OrderChoices =>
    [
        new(Strings.GroupBy, Strings.GroupBy, null, null, null),
        .. new[] { (ListGrouping.Date, Strings.GroupByDate), (ListGrouping.Folder, Strings.Folder), (ListGrouping.Kind, Strings.GroupByKind), (ListGrouping.Website, Strings.URL), (ListGrouping.None, Strings.GroupByNone) }
            .Select(way => new ListOrderChoice(
                way.Item2,
                UseText.GroupBy(way.Item2, chosen: Grouping == way.Item1),
                Grouping == way.Item1 ? "check" : null,
                GroupByCommand,
                way.Item1)),
        new(Strings.SortBy, Strings.SortBy, null, null, null),
        .. SortChoices.Select(sort => new ListOrderChoice(sort.Name, sort.Spoken, sort.Arrow, SortByCommand, sort.Column)),
    ];

    /// <summary>The list as drawn: a heading over each section, its rows unless folded, and accounts on one site folded into one row unless unfolded.</summary>
    internal IReadOnlyList<object> ListedRows
    {
        get
        {
            _underSite.Clear();
            List<object> listed = [];

            foreach (var section in Arranged())
            {
                var collapsed = section.Title.Length > 0 && IsCollapsed(section.Key);

                if (section.Title.Length > 0)
                {
                    listed.Add(new ListSection(section.Key, section.Title, section.Count, collapsed));
                }

                if (collapsed)
                {
                    continue;
                }

                foreach (var part in section.Parts)
                {
                    if (part is not SiteFold site)
                    {
                        listed.Add(part);
                        continue;
                    }

                    var expanded = IsExpanded(site.Key);
                    listed.Add(new SiteRow(site.Key, site.Site, site.Accounts, expanded));

                    if (expanded)
                    {
                        _underSite.UnionWith(site.Accounts);
                        listed.AddRange(site.Accounts);
                    }
                }
            }

            return listed;
        }
    }

    /// <summary>Every row in the order the list draws it with every fold open, which the search's arrows and Return walk.</summary>
    private IEnumerable<EntryRow> InDrawnOrder() =>
        Arranged().SelectMany(section => section.Parts).SelectMany(part => part is SiteFold site ? site.Accounts : [(EntryRow)part]);

    private bool IsCollapsed(string section) => Arrangement.Collapsed.Contains(section) && section != _revealedSection;

    private bool IsExpanded(string site) => Arrangement.Expanded.Contains(site) || site == _revealedSite;

    /// <summary>The sections with their rows and same-site folds, before any fold is applied.</summary>
    private List<ArrangedSection> Arranged() =>
        [.. Sections().Select(section => new ArrangedSection(section.Key, section.Title, section.Rows.Count, Fold(section.Key, section.Rows)))];

    /// <summary>Whether a row is listed under an unfolded same-site row, which draws it indented.</summary>
    internal bool IsUnderSite(EntryRow row) => _underSite.Contains(row);

    /// <summary>A section's heading pressed: folds its rows away, or back.</summary>
    [RelayCommand]
    private void ToggleSection(ListSection section)
    {
        // Open only because it holds the chosen item: pressing it folds it as the person left it.
        if (section.Key == _revealedSection)
        {
            _revealedSection = null;
        }
        else if (!Arrangement.Collapsed.Remove(section.Key))
        {
            Arrangement.Collapsed.Add(section.Key);
        }

        OnPropertyChanged(nameof(ListedRows));
    }

    /// <summary>A same-site row pressed: shows each account under it, or folds them back.</summary>
    [RelayCommand]
    private void ToggleSite(SiteRow site)
    {
        if (site.Key == _revealedSite && !Arrangement.Expanded.Contains(site.Key))
        {
            _revealedSite = null;
        }
        else if (!Arrangement.Expanded.Remove(site.Key))
        {
            Arrangement.Expanded.Add(site.Key);
        }

        OnPropertyChanged(nameof(ListedRows));
    }

    /// <summary>The rows in sections, each with its key and title; one untitled section where the list has none.</summary>
    private IEnumerable<(string Key, string Title, IReadOnlyList<EntryRow> Rows)> Sections()
    {
        var grouping = Grouping;

        if (IsSearching && Rows.Count > 0)
        {
            return ResultSections();
        }

        if (grouping == ListGrouping.None || Rows.Count == 0)
        {
            return Rows.Count == 0 ? [] : [(string.Empty, string.Empty, Rows)];
        }

        if (grouping == ListGrouping.Date)
        {
            var now = _session.Clock.GetLocalNow();
            return Rows.GroupBy(row => RowSections.Of(row.Modified, now))
                .OrderBy(range => range.Key)
                .Select(range => (string.Create(CultureInfo.InvariantCulture, $"date:{range.Key}"), RowSections.Title(range.Key), (IReadOnlyList<EntryRow>)[.. range]));
        }

        if (grouping == ListGrouping.Kind)
        {
            return Rows.GroupBy(row => row.Kind)
                .OrderBy(kind => kind.Key)
                .Select(kind => ($"kind:{kind.Key}", EntryKinds.Label(kind.Key), (IReadOnlyList<EntryRow>)[.. kind]));
        }

        if (grouping == ListGrouping.Folder)
        {
            // Keyed by the group's path, so a folder named like a project is never drawn in the project's section; a blank title sorts last.
            return Rows.GroupBy(row => FolderTitleOf(row.GroupPath).Length > 0 ? row.GroupPath : string.Empty, StringComparer.Ordinal)
                .Select(section => (Key: "folder:" + section.Key, Title: FolderTitleOf(section.Key), Rows: (IReadOnlyList<EntryRow>)[.. section]))
                .OrderBy(section => section.Title.Length == 0)
                .ThenBy(section => section.Title, Comparer<string>.Create(TableSorting.CompareText))
                .ThenBy(section => section.Key, StringComparer.Ordinal)
                .Select(section => (section.Key, section.Title.Length > 0 ? section.Title : Strings.NoFolder, section.Rows));
        }

        // A blank title sorts last, as text does in every list here.
        return Rows.GroupBy(row => row.Site, StringComparer.Ordinal)
            .OrderBy(section => section.Key.Length == 0)
            .ThenBy(section => section.Key, Comparer<string>.Create(TableSorting.CompareText))
            .Select(section => ("site:" + section.Key, section.Key.Length > 0 ? section.Key : Strings.NoWebsite, (IReadOnlyList<EntryRow>)[.. section]));
    }

    /// <summary>
    /// A group's section title: a folder by the name the sidebar gives it, a project's own group by the project's name marked as a project,
    /// and empty for the vault's top level or a group the sidebar does not list as a folder.
    /// </summary>
    private static string FolderTitleOf(string groupPath) =>
        EnvConvention.ProjectOf(groupPath) is { } project ? UseText.ProjectSection(EntryNameSanitizer.Sanitize(project).Text)
        : VaultFolders.IsFolder(groupPath) ? VaultFolders.NameOf(groupPath)
        : string.Empty;

    /// <summary>A section's rows in order, two or more accounts on one website folded together where the first of them stands.</summary>
    private List<object> Fold(string section, IReadOnlyList<EntryRow> rows)
    {
        // A section of one website holds nothing to fold.
        if (Grouping == ListGrouping.Website)
        {
            return [.. rows];
        }

        var bySite = rows.Where(row => row.Site.Length > 0).GroupBy(row => row.Site, StringComparer.Ordinal).Where(site => site.Count() > 1).ToDictionary(site => site.Key, site => (IReadOnlyList<EntryRow>)[.. site], StringComparer.Ordinal);
        HashSet<string> placed = new(StringComparer.Ordinal);
        List<object> parts = [];

        foreach (var row in rows)
        {
            if (!bySite.TryGetValue(row.Site, out var accounts))
            {
                parts.Add(row);
            }
            else if (placed.Add(row.Site))
            {
                parts.Add(new SiteFold($"{section}|{row.Site}", row.Site, accounts));
            }
        }

        return parts;
    }

    /// <summary>The chosen item comes into view: the section and same-site row it is in open while it stays chosen, and the person's own folds are kept.</summary>
    private void RevealSelected()
    {
        var (section, site) = (_revealedSection, _revealedSite);
        _revealedSection = null;
        _revealedSite = null;

        if (Selected is { } row && Arranged().FirstOrDefault(arranged => arranged.Parts.Any(part => ReferenceEquals(part, row) || part is SiteFold fold && fold.Accounts.Contains(row, ReferenceEqualityComparer.Instance))) is { } holding)
        {
            _revealedSection = Arrangement.Collapsed.Contains(holding.Key) ? holding.Key : null;
            _revealedSite = holding.Parts.OfType<SiteFold>().FirstOrDefault(fold => fold.Accounts.Contains(row, ReferenceEqualityComparer.Instance)) is { } folded && !Arrangement.Expanded.Contains(folded.Key) ? folded.Key : null;
        }

        if (section != _revealedSection || site != _revealedSite)
        {
            OnPropertyChanged(nameof(ListedRows));
        }
    }

    /// <summary>The search cleared: what it opened to show a choice folds again as the person left it.</summary>
    private void ForgetReveals()
    {
        if (_revealedSection is null && _revealedSite is null)
        {
            return;
        }

        _revealedSection = null;
        _revealedSite = null;
        OnPropertyChanged(nameof(ListedRows));
    }

    /// <summary>Return in the search: the first item the list shows, unless the arrows or the query already chose one; with every row folded away, the first it would draw.</summary>
    internal void ChooseFirstMatch()
    {
        if (Selected is null && FirstDrawn() is { } first)
        {
            Selected = first;
        }
    }

    /// <summary>The first item the list shows, else the first it would draw with its folds open, or null when it lists none.</summary>
    private EntryRow? FirstDrawn() => ListedRows.OfType<EntryRow>().FirstOrDefault() ?? InDrawnOrder().FirstOrDefault();

    /// <summary>↓ or ↑ in the search moves the choice through the matches in the order the list draws them, starting at the first, as Spotlight's highlight moves.</summary>
    /// <param name="by">1 for the next match, -1 for the one before.</param>
    internal void MoveChoice(int by)
    {
        List<EntryRow> drawn = [.. InDrawnOrder()];

        if (drawn.Count == 0)
        {
            return;
        }

        var at = Selected is { } chosen ? drawn.FindIndex(row => ReferenceEquals(row, chosen)) : -1;
        Selected = drawn[at < 0 ? 0 : Math.Clamp(at + by, 0, drawn.Count - 1)];
    }

    /// <summary>Watches each listed vault's Security check, whose findings the dots show, and shows them now.</summary>
    private void FollowAttention()
    {
        foreach (var check in _attentionChecks)
        {
            check.PropertyChanged -= OnAttentionChanged;
        }

        _attentionChecks.Clear();

        if (_securityChecks is { } checks)
        {
            foreach (var vault in ListedVaults)
            {
                var check = checks(vault);
                check.PropertyChanged += OnAttentionChanged;
                _attentionChecks.Add(check);
            }
        }

        ApplyAttention();
    }

    private void OnAttentionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecommendationsViewModel.Passwords))
        {
            ApplyAttention();
        }
    }

    /// <summary>Marks each row whose password Security's last check found a problem with, read from the check already made, so no password is read here.</summary>
    private void ApplyAttention()
    {
        if (_securityChecks is null)
        {
            return;
        }

        Dictionary<AppVaultSession, HashSet<string>> flagged = new(ReferenceEqualityComparer.Instance);

        foreach (var vault in ListedVaults)
        {
            flagged[vault] = [.. _securityChecks(vault).Passwords.Where(row => !row.IsDismissed).Select(row => row.Finding.EntryUuid)];
        }

        var changed = false;

        foreach (var row in _all.Concat(Rows))
        {
            var needs = flagged.TryGetValue(SessionOf(row), out var uuids) && uuids.Contains(row.Uuid);
            changed |= row.NeedsAttention != needs;
            row.NeedsAttention = needs;
        }

        // A same-site row's dot is read as the row is made, so a changed finding makes the rows again.
        if (changed)
        {
            OnPropertyChanged(nameof(ListedRows));
        }
    }

    private void StopFollowingAttention()
    {
        foreach (var check in _attentionChecks)
        {
            check.PropertyChanged -= OnAttentionChanged;
        }

        _attentionChecks.Clear();
    }
}
