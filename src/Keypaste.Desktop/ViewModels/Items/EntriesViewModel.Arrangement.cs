using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>How Items' list is arranged: its sections and their folds, and the dot on items needing attention.</summary>
internal sealed partial class EntriesViewModel
{
    private readonly List<RecommendationsViewModel> _attentionChecks = [];
    private Func<AppVaultSession, RecommendationsViewModel>? _securityChecks;

    // The section the chosen item is in, open for as long as it is chosen, whatever the person folded.
    private string? _revealedSection;

    /// <summary>One section as arranged before any fold is applied: its rows in drawn order.</summary>
    private sealed record ArrangedSection(string Key, string Title, IReadOnlyList<EntryRow> Rows);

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

            // The chosen item stays in view under the new sections, its section opened if it lands in a folded one.
            RevealSelected();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ListedRows));
            OnPropertyChanged(nameof(OrderChoices));
            OnPropertyChanged(nameof(OrderTitle));
        }
    }

    [RelayCommand]
    private void GroupBy(ListGrouping grouping) => Grouping = grouping;

    /// <summary>
    /// The header's Recent menu (DESIGN, List header; A12): Sort by and its sorts, a line, Ascending and Descending, a line, then Group by,
    /// None and Folder, the ones in force marked; inside a folder, Group by is left out, since its list holds one folder.
    /// </summary>
    internal IReadOnlyList<ListOrderChoice> OrderChoices => OffersGrouping ? [.. SortingChoices, .. GroupingChoices] : SortingChoices;

    /// <summary>Whether grouping can split the list: not inside a folder, whose list holds that folder alone.</summary>
    private bool OffersGrouping => Place != ItemPlace.Folder;

    private IReadOnlyList<ListOrderChoice> SortingChoices =>
    [
        new(Strings.SortBy, Strings.SortBy, null, null, null),
        .. SortChoices.Select(sort => new ListOrderChoice(sort.Name, sort.Spoken, sort.Arrow is null ? null : "check", SortByCommand, sort.Column)),
        ListOrderChoice.Line,
        .. new[] { (false, Strings.Ascending), (true, Strings.Descending) }
            .Select(way => new ListOrderChoice(
                way.Item2,
                UseText.SortWay(way.Item2, chosen: Table.Order?.Descending == way.Item1),
                Table.Order?.Descending == way.Item1 ? "check" : null,
                RunSortCommand,
                way.Item1)),
    ];

    private IReadOnlyList<ListOrderChoice> GroupingChoices =>
    [
        ListOrderChoice.Line,
        new(Strings.GroupBy, Strings.GroupBy, null, null, null),
        .. new[] { (ListGrouping.None, Strings.GroupByNone), (ListGrouping.Folder, Strings.Folder) }
            .Select(way => new ListOrderChoice(
                way.Item2,
                UseText.GroupBy(way.Item2, chosen: Grouping == way.Item1),
                Grouping == way.Item1 ? "check" : null,
                GroupByCommand,
                way.Item1)),
    ];

    /// <summary>The list as drawn: a heading over each section and its rows unless folded, each account its own row (A11).</summary>
    internal IReadOnlyList<object> ListedRows
    {
        get
        {
            List<object> listed = [];

            if (NewRow is { } making)
            {
                listed.Add(making);
            }

            var folds = !IsSearching;

            foreach (var section in Arranged())
            {
                var collapsed = folds && section.Title.Length > 0 && IsCollapsed(section.Key);

                if (section.Title.Length > 0)
                {
                    listed.Add(new ListSection(section.Key, section.Title, section.Rows.Count, collapsed, IsProjectSection(section.Key)) { CanFold = folds });
                }

                if (!collapsed)
                {
                    listed.AddRange(section.Rows);
                }
            }

            return listed;
        }
    }

    /// <summary>Every row in the order the list draws it with every fold open, which the search's arrows and Return walk.</summary>
    private IEnumerable<EntryRow> InDrawnOrder() => Arranged().SelectMany(section => section.Rows);

    private bool IsCollapsed(string section) => Arrangement.Collapsed.Contains(section) && section != _revealedSection;

    /// <summary>The sections with their rows, before any fold is applied.</summary>
    private List<ArrangedSection> Arranged() =>
        [.. Sections().Select(section => new ArrangedSection(section.Key, section.Title, section.Rows))];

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

    /// <summary>The rows in sections, each with its key and title; one untitled section where the list has none.</summary>
    private IEnumerable<(string Key, string Title, IReadOnlyList<EntryRow> Rows)> Sections()
    {
        var grouping = OffersGrouping ? Grouping : ListGrouping.None;

        if (IsSearching && Rows.Count > 0)
        {
            return ResultSections();
        }

        if (grouping == ListGrouping.None || Rows.Count == 0)
        {
            return Rows.Count == 0 ? [] : [(string.Empty, string.Empty, Rows)];
        }

        // By folder: keyed by the group's path, so a folder named like a project is never drawn in the project's section; projects lead (A12), a blank title sorts last.
        return Rows.GroupBy(row => FolderTitleOf(row.GroupPath).Length > 0 ? row.GroupPath : string.Empty, StringComparer.Ordinal)
            .Select(section => (Key: "folder:" + section.Key, Title: FolderTitleOf(section.Key), Rows: (IReadOnlyList<EntryRow>)[.. section]))
            .OrderBy(section => section.Title.Length == 0)
            .ThenBy(section => !IsProjectSection(section.Key))
            .ThenBy(section => section.Title, Comparer<string>.Create(TableSorting.CompareText))
            .ThenBy(section => section.Key, StringComparer.Ordinal)
            .Select(section => (section.Key, section.Title.Length > 0 ? section.Title : Strings.NoFolder, section.Rows));
    }

    /// <summary>
    /// A group's section title: a folder by the name the sidebar gives it, a project's own group by the project's name marked as a project,
    /// and empty for No folder or a group the sidebar does not list as a folder.
    /// </summary>
    private static string FolderTitleOf(string groupPath) =>
        EnvConvention.ProjectOf(groupPath) is { } project ? EntryNameSanitizer.Sanitize(project).Text
        : VaultFolders.IsFolder(groupPath) ? VaultFolders.NameOf(groupPath)
        : string.Empty;

    // A section keyed by a project's own group, whose heading draws its name as a project's.
    private static bool IsProjectSection(string key) => key.StartsWith("folder:", StringComparison.Ordinal) && EnvConvention.ProjectOf(key["folder:".Length..]) is not null;

    /// <summary>The chosen item comes into view: the section it is in opens while it stays chosen, and the person's own folds are kept.</summary>
    private void RevealSelected()
    {
        var section = _revealedSection;
        _revealedSection = null;

        if (Arrangement.Collapsed.Count > 0 && Selected is { } row && Arranged().FirstOrDefault(arranged => arranged.Rows.Contains(row, ReferenceEqualityComparer.Instance)) is { } holding)
        {
            _revealedSection = Arrangement.Collapsed.Contains(holding.Key) ? holding.Key : null;
        }

        if (section != _revealedSection)
        {
            OnPropertyChanged(nameof(ListedRows));
        }
    }

    /// <summary>The search cleared: what it opened to show a choice folds again as the person left it.</summary>
    private void ForgetReveals()
    {
        if (_revealedSection is null)
        {
            return;
        }

        _revealedSection = null;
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

        foreach (var row in _all.Concat(Rows))
        {
            row.NeedsAttention = flagged.TryGetValue(SessionOf(row), out var uuids) && uuids.Contains(row.Uuid);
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
