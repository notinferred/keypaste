using System.Collections.ObjectModel;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The sheet that gives projects, folders or items an answer of their own: what to tick, the answer, and until when.</summary>
internal sealed partial class AddPlacesViewModel : AgentSheetViewModel
{
    private readonly Func<IReadOnlyList<AccessPlace>, AccessRule, AccessEnd?, Task<string?>> _save;
    private readonly Action _close;
    private readonly HashSet<SeenRow> _ticked = [];
    private readonly Dictionary<SeenRow, AccessPlace> _places = [];
    private readonly List<SeenRow> _all = [];
    private readonly DateTimeOffset _now;
    private AllowTerms _allow;
    private AccessRule _answer;
    private AccessEnd? _end;

    /// <param name="title">Its title.</param>
    /// <param name="access">The vault's environments and what it holds.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <param name="allow">What Without asking comes to for whom it is about.</param>
    /// <param name="save">Saves the answer for the places ticked.</param>
    /// <param name="close">Closes it.</param>
    internal AddPlacesViewModel(string title, IAgentAccess access, DateTimeOffset now, AllowTerms allow, Func<IReadOnlyList<AccessPlace>, AccessRule, AccessEnd?, Task<string?>> save, Action close)
        : base(title, close)
    {
        (_save, _close, _now, _allow) = (save, close, now, allow);
        (_answer, _end) = allow.WhyNot is null ? (AccessRule.Allow, allow.FirstEnd) : (AccessRule.Ask, null);
        AccessPlace vault = new() { Vault = access.Current.Vault };

        Group(Strings.Projects, access.Places.Select(place => (
            $"{ShownName.Of(place.Project, AgentPageViewModel.LongestName)} {ShownName.Of(place.Environment)}",
            "box",
            true,
            vault with { Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) })));
        Group(Strings.Folders, access.Holds.Folders.Select(folder => (ShownName.Of(folder.Name, AgentPageViewModel.LongestName), "folder", false, vault with { Folder = folder.Id, FolderName = folder.Name })));
        Group(Strings.Items, access.Holds.Items.Select(item => (ShownName.Of(item.Title, AgentPageViewModel.LongestName) + Word.Join(SettingWords.InFolder(access.Current.FolderToTellApart(item.Id))), item.Icon, item.IsName, vault with { Item = item.Id })));

        FindWords = UseText.SearchItems(access.Holds.Items.Count);
        Answer = new AgentSettingRow(Said());
        List();
    }

    /// <summary>What can be ticked, under headings.</summary>
    internal ObservableCollection<SeenRow> Rows { get; } = [];

    /// <summary>What is searched for.</summary>
    [ObservableProperty]
    internal partial string Find { get; set; } = string.Empty;

    /// <summary>What the empty search box says.</summary>
    internal string FindWords { get; }

    /// <summary>Whether the search found nothing.</summary>
    internal bool FindsNothing => Rows.Count == 0;

    /// <summary>The answer they get, and until when.</summary>
    internal AgentSettingRow Answer { get; }

    /// <summary>Whether something is ticked.</summary>
    internal bool CanAdd => _ticked.Count > 0;

    partial void OnFindChanged(string value) => List();

    /// <summary>Goes by what holds of the agent now. Without asking was chosen for the run there was, so it goes back to Asks once another would get it or none.</summary>
    /// <param name="allow">What Without asking comes to now.</param>
    internal void Follow(AllowTerms allow)
    {
        var isForAnother = allow.Standing?.NextRun != _allow.Standing?.NextRun;
        _allow = allow;

        if (_answer == AccessRule.Allow && (isForAnother || allow.WhyNot is not null))
        {
            (_answer, _end, Problem) = (AccessRule.Ask, null, Strings.BackToAsksToolStartedAgain);
        }

        Answer.Words = Said();
    }

    /// <summary>Saves the answer for what is ticked.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        if (await TryAsync(() => _save([.. _ticked.Select(row => _places[row])], _answer, _end)))
        {
            _close();
        }
    }

    private void Group(string heading, IEnumerable<(string Name, string Icon, bool IsName, AccessPlace Place)> places)
    {
        List<SeenRow> rows = [];

        foreach (var (name, icon, isName, place) in places)
        {
            SeenRow row = null!;
            row = new SeenRow(name, () => Tick(row)) { Icon = icon, IsName = isName, Holds = () => _ticked.Contains(row) };
            _places.Add(row, place);
            rows.Add(row);
        }

        if (rows.Count > 0)
        {
            _all.Add(new SeenRow(heading, null));
            _all.AddRange(rows);
        }
    }

    private void Tick(SeenRow row)
    {
        if (!_ticked.Remove(row))
        {
            _ticked.Add(row);
        }

        row.Refresh(false, false);
        OnPropertyChanged(nameof(CanAdd));
        AddCommand.NotifyCanExecuteChanged();
    }

    private void List()
    {
        var words = Find.Trim();
        SeenRow? heading = null;
        Rows.Clear();

        foreach (var row in _all)
        {
            if (row.IsHeading)
            {
                heading = row;
                continue;
            }

            var at = words.Length == 0 ? 0 : row.Name.IndexOf(words, StringComparison.CurrentCultureIgnoreCase);

            if (at < 0)
            {
                continue;
            }

            if (heading is not null)
            {
                Rows.Add(heading);
                heading = null;
            }

            row.Found = words.Length == 0 ? [] : [new TextSpan(at, Math.Min(words.Length, row.Name.Length - at))];
            Rows.Add(row);
        }

        OnPropertyChanged(nameof(FindsNothing));
    }

    private AgentSettingWords Said() => new("answer", [new Word(Strings.AnswerLabel)], SettingWords.Answer(_answer))
    {
        Signs = AnswerSigns.Of([_answer]),
        Until = _answer == AccessRule.Allow ? _allow.EndWords(_end, _now) : string.Empty,
        Choices =
        [
            .. new[] { AccessRule.Ask, AccessRule.Allow, AccessRule.Block }.SelectMany(answer => answer == AccessRule.Allow && _allow.WhyNot is { } why ? AllowTerms.Blocked(why, isChosen: false) :
                [new AgentSettingChoice(SettingWords.Answer(answer), answer == _answer, new RelayCommand(() => Say(answer, answer != AccessRule.Allow ? null : _answer == answer ? _end : _allow.FirstEnd))) { Signs = AnswerSigns.Of([answer]) }]),
            .. _answer != AccessRule.Allow ? [] : (IEnumerable<AgentSettingChoice>)
            [
                AgentSettingChoice.Rule,
                .. _allow.Ends(_now).Select(end => new AgentSettingChoice(end.Words, end.End == _end, new RelayCommand(() => Say(_answer, end.End)))),
            ],
        ],
    };

    private void Say(AccessRule answer, AccessEnd? end)
    {
        (_answer, _end, Problem) = (answer, end, string.Empty);
        Answer.Words = Said();
    }
}
