using System.Collections.ObjectModel;
using System.ComponentModel;
using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The Agents screen: the agents connected, the page of the one chosen or of all of them, and the sheets that connect a tool and change
/// what is set. With one agent, its page holds every setting; with more, All agents does, and each agent's page only its own.
/// </summary>
internal sealed partial class AgentsViewModel : ObservableObject, IAgentPageOwner, IDisposable
{
    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly ClipboardCountdown? _clipboard;
    private readonly TimeProvider _clock;
    private readonly Action _showLog;
    private string _unsaved = string.Empty;

    /// <param name="access">What decides, and what there is to pick from.</param>
    /// <param name="tools">The tools keypaste can be added to.</param>
    /// <param name="clipboard">Where Copy puts what to type, or null for none.</param>
    /// <param name="clock">Tells the time.</param>
    /// <param name="showLog">Shows the activity log.</param>
    internal AgentsViewModel(IAgentAccess access, IAgentTools tools, ClipboardCountdown? clipboard, TimeProvider clock, Action showLog)
    {
        (_access, _tools, _clipboard, _clock, _showLog) = (access, tools, clipboard, clock, showLog);
        _access.Changed += OnAccessChanged;
        Refresh();
    }

    /// <summary>The requests nobody answered in time, over the agents, or null where none are kept.</summary>
    internal WaitingForYouViewModel? WaitingForYou { get; init; }

    /// <summary>The agents connected.</summary>
    internal ObservableCollection<AgentListRow> Agents { get; } = [];

    /// <summary>What is set to Never and has no page to change it on, under the agents.</summary>
    internal ObservableCollection<AgentSettingRow> Refused { get; } = [];

    /// <summary>Whether anything is.</summary>
    internal bool HasRefused => Refused.Count > 0;

    /// <summary>How many there are.</summary>
    internal string Count => UseText.Count(Agents.Count);

    /// <summary>Whether no agent is connected or asks without a name.</summary>
    internal bool IsEmpty => Agents.Count == 0 && !_access.HasUnnamed;

    /// <summary>Whether the list offers All agents: beside more than one, and where the only one that asks has no name to list it by.</summary>
    internal bool OffersAll => Agents.Count > 1 || (Agents.Count == 0 && _access.HasUnnamed);

    /// <summary>The agent chosen, or null while All agents or nothing is.</summary>
    [ObservableProperty]
    internal partial AgentListRow? Chosen { get; set; }

    /// <summary>The two pages each agent has and the one in view, which stays as the person moves between agents.</summary>
    internal AgentTabsViewModel Tabs { get; } = new();

    /// <summary>The page shown, or null while no agent is connected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPage), nameof(ShowsAll))]
    internal partial AgentPageViewModel? Page { get; private set; }

    /// <summary>Whether a page shows.</summary>
    internal bool HasPage => Page is not null;

    /// <summary>Whether the page of all agents shows.</summary>
    internal bool ShowsAll => Page is { IsAll: true };

    /// <summary>Whether a narrow window shows the page rather than the list.</summary>
    [ObservableProperty]
    internal partial bool ShowsDetail { get; set; }

    /// <summary>The sheet over the window, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Connect), nameof(AddPlaces), nameof(OwnQuestion), nameof(Disconnecting))]
    internal partial AgentSheetViewModel? Sheet { get; private set; }

    /// <summary>The sheet that connects a tool, while it shows.</summary>
    internal ConnectAgentViewModel? Connect => Sheet as ConnectAgentViewModel;

    /// <summary>The sheet that adds places to a page, while it shows.</summary>
    internal AddPlacesViewModel? AddPlaces => Sheet as AddPlacesViewModel;

    /// <summary>The sheet that stops a tool's own question or lets it ask again, while it shows.</summary>
    internal OwnQuestionViewModel? OwnQuestion => Sheet as OwnQuestionViewModel;

    /// <summary>The sheet that disconnects an agent, while it shows.</summary>
    internal DisconnectSheetViewModel? Disconnecting => Sheet as DisconnectSheetViewModel;

    /// <summary>Why a change wasn't saved, or else why what is set isn't followed; empty for neither.</summary>
    internal string Problem => _unsaved.Length > 0 ? _unsaved : _access.Moved is not null && HasPage ? string.Empty : _access.RulesProblem;

    /// <summary>Whether there is one.</summary>
    internal bool HasProblem => Problem.Length > 0;

    /// <summary>Locks the vault it is about.</summary>
    internal Func<Task> Lock { get; init; } = () => Task.CompletedTask;

    /// <summary>Shows the activity log's file in its folder.</summary>
    internal Func<Task> ShowLogFile { get; init; } = () => Task.CompletedTask;

    /// <summary>Told once the screen closes, so what it reads from ends with it.</summary>
    internal Action? Closed { get; init; }

    /// <inheritdoc/>
    public void Dispose()
    {
        Closed?.Invoke();
        _access.Changed -= OnAccessChanged;
        Page?.Leave();
        Show(null);
    }

    /// <inheritdoc/>
    public async Task<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change, AgentStanding? shown = null)
    {
        // Until the person says which vault this is, a sentence can't say which one it is for.
        var isUnfit = false;
        var problem = _access.Moved is not null || _access.Current.MayBe.Count > 0 ? Strings.SayWhichVaultFirst : await _access.SaveAsync(Fitting, shown) ?? (isUnfit ? Strings.AnotherSettingStandsInTheWay : null);
        _unsaved = Sheet is null ? problem ?? string.Empty : string.Empty;
        TellProblem();
        return problem;

        // The very sentences given come back where no way to change them fits.
        AccessSentences Fitting(LinkedAccess access)
        {
            var changed = change(access);
            isUnfit = ReferenceEquals(changed, access.Sentences);
            return changed;
        }
    }

    /// <inheritdoc/>
    public async Task SettleMoveAsync(bool isMoved)
    {
        _unsaved = await _access.SettleMoveAsync(isMoved) ?? string.Empty;
        TellProblem();
    }

    /// <inheritdoc/>
    public async Task LetAnyProgramAsync(string agent, bool isAny)
    {
        _unsaved = await _access.LetAnyProgramAsync(agent, isAny) ?? string.Empty;
        TellProblem();
    }

    /// <inheritdoc/>
    public Task LockAsync() => Lock();

    /// <inheritdoc/>
    public Task ShowLogFileAsync() => ShowLogFile();

    /// <inheritdoc/>
    public void Show(AgentSheetViewModel? sheet)
    {
        var before = Sheet;
        Sheet = sheet;
        (before as IDisposable)?.Dispose();
    }

    /// <inheritdoc/>
    public void Repair(ConnectedAgent agent)
    {
        Show(null);
        Sheet = new ConnectAgentViewModel(_access, _tools, _clipboard, _clock, () => Show(null), agent, isAgain: false);
    }

    /// <inheritdoc/>
    public void ConnectAgain(ConnectedAgent agent)
    {
        Show(null);
        Sheet = new ConnectAgentViewModel(_access, _tools, _clipboard, _clock, () => Show(null), agent, isAgain: true);
    }

    /// <inheritdoc/>
    public void Disconnect(ConnectedAgent agent) => Show(new DisconnectSheetViewModel(_access, _tools, _clipboard, agent, () => Show(null)));

    /// <inheritdoc/>
    [RelayCommand]
    public void ShowAll()
    {
        Chosen = null;
        OpenPage(null);
        ShowsDetail = true;
    }

    /// <inheritdoc/>
    public void ShowLog() => _showLog();

    /// <summary>Opens an agent's page, also when it is chosen already and a narrow window shows the list.</summary>
    /// <param name="row">Its row.</param>
    internal void Open(AgentListRow row)
    {
        Chosen = row;
        ShowsDetail = true;
    }

    /// <summary>Opens an agent's page from elsewhere in the app.</summary>
    /// <param name="name">The name its requests carry; one that isn't listed opens nothing.</param>
    internal void OpenAgent(string name)
    {
        if (RowOf(name) is { } row)
        {
            Open(row);
        }
    }

    /// <summary>
    /// Opens the page of the agent that asks at the settings that decide its request, which are changed there for that agent alone. For a tool that has no page
    /// it opens what hides a key from all agents, or else the sheet that connects the tool.
    /// </summary>
    /// <param name="question">The request, as the person is asked about it.</param>
    /// <param name="request">What the page shows of it, or null where it waits nowhere.</param>
    internal void OpenSettings(AgentQuestion question, RequestNoticeViewModel? request)
    {
        var row = RowOf(question.Ask);

        if (row is null && !question.Ask.HiddenKeyExists)
        {
            request?.Dispose();
            ConnectToolOf(question.Ask);
            return;
        }

        OpenSettings(DecidingSettings.Of(row?.Agent.Name, question, _access.Current, _access.Contents, _clock.GetLocalNow()), request);
    }

    /// <summary>Opens an agent's page at settings and marks their rows. Where no row is for them it opens with nothing marked, and an agent that isn't listed opens nothing.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="request">The request they decide, for the page to show, or null for none.</param>
    internal void OpenSettings(DecidingSettings settings, RequestNoticeViewModel? request = null)
    {
        var row = settings.Agent is { } name ? RowOf(name) : null;

        if (row is null && settings.Agent is not null)
        {
            return;
        }

        Show(null);
        Tabs.Chosen = settings.Tab;

        if (row is null)
        {
            ShowAll();
        }
        else
        {
            Open(row);
        }

        Page!.Reach(settings);
        Page.Show(request);
    }

    /// <summary>Opens the sheet that connects the tool a request is from: again where it is connected and something else asks by its name, and the choice of tools for one without a name.</summary>
    /// <param name="ask">The request.</param>
    internal void ConnectToolOf(AgentAsk ask)
    {
        if (RowOf(ask) is { Agent: { } agent })
        {
            if (agent.Standing is { Confirmed: AgentConfirmation.No })
            {
                ConnectAgain(agent);
            }
            else
            {
                Repair(agent);
            }

            return;
        }

        var name = ask.Who.Name is { } given && AgentNames.IsNamed(given) ? given : null;
        var tool = _tools.Tools.FirstOrDefault(each => string.Equals(each.Id, name, StringComparison.Ordinal));
        OpenConnect(tool?.Id);

        if (tool is null && name is not null)
        {
            Connect!.StartNamed(name);
        }
    }

    private AgentListRow? RowOf(AgentAsk ask) => ask.Who.Name is { } name ? RowOf(name) : null;

    private AgentListRow? RowOf(string name) => Agents.FirstOrDefault(row => string.Equals(row.Agent.Name, name, StringComparison.Ordinal));

    /// <summary>Goes back to the list in a narrow window.</summary>
    [RelayCommand]
    private void CloseDetail() => ShowsDetail = false;

    /// <summary>Opens the sheet that connects a tool.</summary>
    [RelayCommand]
    private void StartConnect() => OpenConnect(null);

    /// <summary>Opens the sheet that connects a tool, from elsewhere in the app too.</summary>
    /// <param name="toolId">The tool to connect, or null to ask which.</param>
    internal void OpenConnect(string? toolId)
    {
        Show(null);
        Sheet = new ConnectAgentViewModel(_access, _tools, _clipboard, _clock, () => Show(null));

        if (toolId is not null)
        {
            Connect!.Start(toolId);
        }
    }

    partial void OnPageChanged(AgentPageViewModel? oldValue, AgentPageViewModel? newValue) => oldValue?.Leave();

    partial void OnChosenChanged(AgentListRow? value)
    {
        if (value is not null)
        {
            OpenPage(value.Agent);
        }
    }

    private void OpenPage(ConnectedAgent? agent)
    {
        if (Page is not { } page || page.Agent?.Name != agent?.Name || page.IsAll != agent is null)
        {
            Page = new AgentPageViewModel(_access, _tools, _clock, this, Tabs, agent);
        }
    }

    private void OnAccessChanged(object? sender, EventArgs e) => Refresh();

    private void TellProblem()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Problem)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasProblem)));
    }

    private void Refresh()
    {
        // One whose bridge gave no usable name can have no settings of its own, so it follows All agents and has no page.
        List<ConnectedAgent> known = [.. _access.Agents.Where(agent => AgentNames.IsNamed(agent.Name))];

        for (var index = Agents.Count - 1; index >= 0; index--)
        {
            if (!known.Any(agent => agent.Name == Agents[index].Agent.Name))
            {
                Agents.RemoveAt(index);
            }
        }

        foreach (var (index, agent) in known.Index())
        {
            if (index >= Agents.Count || Agents[index].Agent.Name != agent.Name)
            {
                var row = Agents.Skip(index).FirstOrDefault(each => each.Agent.Name == agent.Name);

                if (row is null)
                {
                    Agents.Insert(index, new AgentListRow(agent));
                }
                else
                {
                    Agents.Move(Agents.IndexOf(row), index);
                }
            }

            Agents[index].Agent = agent;
            Agents[index].Overrides = known.Count < 2 ? 0 : new AgentAccessTree(_access, Who.Agent(agent.Name), _access.Contents, _clock.GetLocalNow()).OwnCount;
        }

        AgentSettingRow.Show(Refused, new RefusedTools(_access.Current, known.Select(agent => agent.Name).ToHashSet(StringComparer.Ordinal), change => SaveAsync(change)).Rows);
        ShowRight();
        TellProblem();
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasRefused)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsEmpty)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(OffersAll)));
    }

    // The page shown stays while its agent does, and All agents while a request it was opened for does; else the only agent's page is chosen by itself, and All agents beside several.
    private void ShowRight()
    {
        var shown = Page?.Agent is { } agent ? Agents.FirstOrDefault(row => row.Agent.Name == agent.Name) : null;

        if (Page is { IsAll: true, HasRequest: true } deciding)
        {
            deciding.Refresh(null);
        }
        else if (IsEmpty)
        {
            (Chosen, Page) = (null, null);
        }
        else if (shown is not null)
        {
            Chosen = shown;
            Page!.Refresh(shown.Agent);
        }
        else if (!OffersAll)
        {
            Chosen = Agents[0];
            Page!.Refresh(Agents[0].Agent);
        }
        else if (Page is { IsAll: true } all)
        {
            all.Refresh(null);
        }
        else
        {
            Chosen = null;
            OpenPage(null);
        }
    }
}
