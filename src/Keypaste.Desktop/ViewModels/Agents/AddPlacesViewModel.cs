using System.Collections.ObjectModel;
using Keypaste.Access;
using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The sheet that adds places to a page: what to tick, and where they get an answer of their own, which and until when.</summary>
internal sealed partial class AddPlacesViewModel : AgentSheetViewModel
{
    private readonly Func<IReadOnlyList<AddablePlace>, AccessRule, AccessEnd?, Task<string?>> _save;
    private readonly Action _close;
    private readonly HashSet<SeenRow> _ticked = [];
    private readonly Dictionary<SeenRow, AddablePlace> _places = [];
    private readonly List<SeenRow> _all = [];
    private readonly DateTimeOffset _now;
    private AllowTerms _allow = AllowTerms.OfAllAgents;
    private AccessRule _answer;
    private AccessEnd? _end;

    /// <param name="title">Its title.</param>
    /// <param name="groups">What can be ticked, under the heading of each group.</param>
    /// <param name="items">How many items the vault holds.</param>
    /// <param name="answer">The time, whose offset is the person's, and what Without asking comes to for whom it is about; null where what is ticked gets no answer.</param>
    /// <param name="save">Saves what is ticked, with its answer.</param>
    /// <param name="close">Closes it.</param>
    internal AddPlacesViewModel(string title, IReadOnlyList<(string Heading, IEnumerable<AddablePlace> Places)> groups, int items, (DateTimeOffset Now, AllowTerms Allow)? answer, Func<IReadOnlyList<AddablePlace>, AccessRule, AccessEnd?, Task<string?>> save, Action close)
        : base(title, close)
    {
        (_save, _close, HasAnswer) = (save, close, answer is not null);

        if (answer is { } given)
        {
            (_now, _allow) = given;
        }

        // Every place can be ticked here, everything among them, so more than asking is only ever the person's choice.
        _answer = AccessRule.Ask;

        foreach (var (heading, places) in groups)
        {
            Group(heading, places);
        }

        FindWords = UseText.SearchItems(items);
        Answer = new AgentSettingRow(Said());
        List();
    }

    /// <summary>The vault's folders and items, which both pages can add.</summary>
    internal static IReadOnlyList<(string Heading, IEnumerable<AddablePlace> Places)> FoldersAndItems(IAgentAccess access)
    {
        AccessPlace vault = new() { Vault = access.Current.Vault };
        var contents = access.Contents;
        return
        [
            (Strings.Folders, contents.Folders.Select(folder => new AddablePlace(ShownName.Of(folder.Name, AgentPageViewModel.LongestName), "folder", false, vault with { Folder = folder.Id, FolderName = folder.Name }))),
            (Strings.Items, contents.Items.Select(item => new AddablePlace(ShownName.Of(item.Name.Title, AgentPageViewModel.LongestName) + Word.Join(SettingWords.InFolder(access.Current.FolderToTellApart(item.Id))), EntryKinds.Icon(EntryKinds.Of(item.Kind)), item.Projects.Count > 0 && EnvConvention.IsValidKey(item.Name.Title, out _), vault with { Item = item.Id }))),
        ];
    }

    /// <summary>The vault's projects, each whole and by its environments.</summary>
    internal static (string Heading, IEnumerable<AddablePlace> Places) Projects(IAgentAccess access)
    {
        AccessPlace vault = new() { Vault = access.Current.Vault };
        return (Strings.Projects, access.Places.GroupBy(place => place.ProjectId, StringComparer.Ordinal).SelectMany(project => project.Select(place => Row(place, place.Environment)).Prepend(Row(project.First(), null))));

        AddablePlace Row(AskedPlace place, string? environment)
        {
            var at = vault with { Project = place.ProjectId, Stage = environment is null ? null : place.EnvironmentId, Names = new ProjectNames(place.Project, environment) };
            return new AddablePlace(Word.Join(SettingWords.Place(at)), "box", true, at);
        }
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

    /// <summary>Whether what is ticked gets an answer.</summary>
    internal bool HasAnswer { get; }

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

    private void Group(string heading, IEnumerable<AddablePlace> places)
    {
        List<SeenRow> rows = [];

        foreach (var place in places)
        {
            SeenRow row = null!;
            row = new SeenRow(place.Name, () => Tick(row)) { Icon = place.Icon, IsName = place.IsName };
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

        row.IsOn = _ticked.Contains(row);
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
                [new AgentSettingChoice(SettingWords.Answer(answer), answer == _answer, new RelayCommand(() => Say(answer, answer == _answer ? _end : null))) { Signs = AnswerSigns.Of([answer]) }]),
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
