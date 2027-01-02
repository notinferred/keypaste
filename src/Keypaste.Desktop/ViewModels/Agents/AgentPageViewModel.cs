using System.ComponentModel;
using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// An agent's page, or that of all agents: who it is and what to know of it, over two pages, what it can find (<see cref="Scope"/>) and
/// what happens when it uses something (<see cref="Access"/>). A change on an agent's page is for that agent alone.
/// </summary>
internal sealed partial class AgentPageViewModel : ObservableObject
{
    /// <summary>The limit for short labels outside the choice of a project or folder.</summary>
    internal const int LongestName = 64;

    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly TimeProvider _clock;
    private readonly IAgentPageOwner _owner;
    private bool _isForAgentAlone;

    /// <param name="access">What decides, and what there is to pick from.</param>
    /// <param name="tools">The tools, for what loads keypaste and the question a tool asks by itself.</param>
    /// <param name="clock">Tells the time.</param>
    /// <param name="owner">The screen it is on.</param>
    /// <param name="tabs">Its two pages and the one in view, which stays as the person moves between agents.</param>
    /// <param name="agent">Whose page it is, or null for all agents.</param>
    internal AgentPageViewModel(IAgentAccess access, IAgentTools tools, TimeProvider clock, IAgentPageOwner owner, AgentTabsViewModel tabs, ConnectedAgent? agent)
    {
        (_access, _tools, _clock, _owner, Tabs, Agent) = (access, tools, clock, owner, tabs, agent);
        Scope = new AgentScopeViewModel(access, owner, tabs, clock);
        Access = new AgentAccessViewModel(access, tools, clock, owner);
        tabs.PropertyChanged += OnTabChanged;
        Refresh(agent);
    }

    /// <summary>The two pages and the one in view.</summary>
    internal AgentTabsViewModel Tabs { get; }

    /// <summary>What it can find.</summary>
    internal AgentScopeViewModel Scope { get; }

    /// <summary>What happens when it uses something.</summary>
    internal AgentAccessViewModel Access { get; }

    /// <summary>The look for the question its tool asks by itself.</summary>
    internal Task Looking => Access.Looking;

    /// <summary>Whose page it is, or null for all agents.</summary>
    internal ConnectedAgent? Agent { get; private set; }

    /// <summary>Whether it is the page of all agents.</summary>
    internal bool IsAll => Agent is null;

    /// <summary>What it is called.</summary>
    internal string Title => Agent is null ? Strings.AllAgents : ShownName.Of(Agent.Title, LongestName);

    /// <summary>The tool's mark, or null for the plain icon.</summary>
    internal string? Mark => Marks.OfTool(Agent?.Tool);

    /// <summary>The icon where there is no mark.</summary>
    internal string Icon => IsAll ? "users" : "cpu";

    /// <summary>Who made it and where it is, under its name.</summary>
    internal IReadOnlyList<Word> Where => Agent?.Maker is { } maker ? [new Word(maker.Words.TrimEnd('.') + ". "), .. At] : At;

    private IReadOnlyList<Word> At => Agent switch
    {
        null => [],
        { Presence: AgentPresence.InSession, Folder: { Length: > 0 } folder } => [new Word(Strings.InFolderWord), new Word(ShownName.Of(folder, LongestName), IsName: true)],
        { Presence: AgentPresence.InSession } => [new Word(Strings.InSession)],
        { Presence: AgentPresence.NotLoaded } => [new Word(Strings.NotLoadedYet)],
        _ => [new Word(Strings.RecentlySeen)],
    };

    /// <summary>The marks of the agents it is for, on the page of all of them.</summary>
    internal IReadOnlyList<string> AllMarks { get; private set; } = [];

    /// <summary>What to do so its tool loads keypaste, or nothing.</summary>
    internal IReadOnlyList<Word> LoadWords { get; private set; } = [];

    /// <summary>Whether its tool holds keypaste and hasn't loaded it.</summary>
    internal bool AwaitsLoad => Agent?.Presence == AgentPresence.NotLoaded;

    /// <summary>What the person has to see or to say before what the page sets can hold.</summary>
    internal IReadOnlyList<AgentPageNote> Notes { get; private set; } = [];

    /// <summary>What to know of which program its settings are for, each on a note of its own.</summary>
    internal IReadOnlyList<AgentPageFact> Facts { get; private set; } = [];

    /// <summary>Reads everything again, keeping the rows that stay.</summary>
    /// <param name="agent">What is known of the agent now, or null for all agents.</param>
    internal void Refresh(ConnectedAgent? agent)
    {
        Fill(agent);
        Access.LookForQuestion(agent);
    }

    /// <summary>The request the person came to its settings from, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRequest))]
    internal partial RequestNoticeViewModel? Request { get; private set; }

    /// <summary>Whether the person came from a request.</summary>
    internal bool HasRequest => Request is not null;

    /// <summary>Shows the request the person came from, in place of one before it.</summary>
    /// <param name="request">The request, or null where they came from none.</param>
    internal void Show(RequestNoticeViewModel? request)
    {
        Drop();
        Request = request;
        Access.Request = request;

        if (request is not null)
        {
            request.Withdrawn += OnWithdrawn;
            request.Allow = Agent is { } agent ? new AllowTerms(agent.Standing, agent.Title) : AllowTerms.OfAllAgents;
            request.MarkedRows = Tabs.ShowsAccess ? Access.Reached.Count : Scope.Reached.Count;
            request.Follow();
            request.PropertyChanged += OnRequestChanged;
        }
    }

    /// <summary>Puts the notice away with the marks it explains.</summary>
    [RelayCommand]
    private void DismissRequest()
    {
        Show(null);
        _isForAgentAlone = false;
        Access.Unmark();
        Scope.Unmark();
        FillShown();
    }

    private void Drop()
    {
        Request?.Withdrawn -= OnWithdrawn;
        Request?.PropertyChanged -= OnRequestChanged;
        Request?.Dispose();
    }

    private void OnWithdrawn(object? sender, EventArgs e) => DismissRequest();

    // A menu read while it waited says what each answer would do to it.
    private void OnRequestChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) && Request is { HasEnded: true })
        {
            FillShown();
        }
    }

    /// <summary>Marks the rows of settings and has the view bring the person to them. Its page for them is in view, and from then on it changes this agent alone, also where it is the only one.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>Whether any of them has a row here.</returns>
    internal bool Reach(DecidingSettings settings)
    {
        _isForAgentAlone = true;
        FillShown();
        return settings.Scope.Count > 0 ? Scope.Reach(settings.Scope) : Access.Reach(settings.Access);
    }

    /// <summary>Ends it, so a look still under way shows nothing.</summary>
    internal void Leave()
    {
        Tabs.PropertyChanged -= OnTabChanged;
        Access.Leave();
        Drop();
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Tabs.Chosen))
        {
            FillShown();
        }
    }

    // Only the page in view is read, since what each row gets is worked out from every item.
    private void FillShown()
    {
        var isBesideAll = Agent is not null && _access.Agents.Count > 1;

        // The only agent's page holds what all agents follow, unless settings of its own are left from when it wasn't.
        var who = Agent is { } agent && (isBesideAll || _isForAgentAlone || HasOwn(agent)) ? Who.Agent(agent.Name) : Who.AllAgents;

        if (Tabs.ShowsAccess)
        {
            Access.Fill(who, Agent, Title, isBesideAll);
        }
        else
        {
            Scope.Fill(who, Title, isBesideAll);
        }
    }

    private bool HasOwn(ConnectedAgent agent) =>
        new AgentAccessTree(_access, Who.Agent(agent.Name), _access.Contents, _clock.GetLocalNow()).OwnCount > 0;

    private void Fill(ConnectedAgent? agent)
    {
        Agent = agent;
        AllMarks = IsAll ? [.. _access.Agents.Select(each => Marks.OfTool(each.Tool)).OfType<string>().Distinct(StringComparer.Ordinal)] : [];
        LoadWords = AwaitsLoad ? LoadWordsOf() : [];
        List<AgentPageFact> facts = [.. Unproven(agent), .. FactsOf(agent?.Standing)];

        if (!facts.SequenceEqual(Facts))
        {
            Facts = facts;
        }

        List<AgentPageNote> notes = [.. _access.Refusal is { } refusal ? [Refused(refusal)] : (IEnumerable<AgentPageNote>)[], .. _access.Moved is { } moved ? [WhichVault(moved)] : (IEnumerable<AgentPageNote>)[], .. agent?.Standing?.Confirmed == AgentConfirmation.No ? [NotYours()] : (IEnumerable<AgentPageNote>)[]];

        // The same notes stay as they are, so the keyboard stays on their buttons.
        if (!notes.Select(note => note.Spoken).SequenceEqual(Notes.Select(note => note.Spoken), StringComparer.Ordinal))
        {
            Notes = notes;
        }

        FillShown();
        OnPropertyChanged(string.Empty);
    }

    private AgentPageNote Refused(AgentsRefusal refusal) => new(
        string.Empty,
        [new Word(refusal.IsLog ? UseText.EveryRequestIsRefused(refusal.Reason) : UseText.AgentsCantReach(refusal.Reason))],
        string.Empty,
        [
            refusal.IsLog
                ? new AgentSettingChoice(ShownPath.InFolderLabel, false, new AsyncRelayCommand(_owner.ShowLogFileAsync))
                : new AgentSettingChoice(Strings.LockAndTryAgain, false, new AsyncRelayCommand(_owner.LockAsync)),
        ]);

    private AgentPageNote WhichVault(MovedVault vault) => new(
        Strings.IsThisTheSameVaultMoved,
        UseText.WhereItWas(ShownName.Of(vault.Name, LongestName), vault.From, vault.Now),
        Strings.IfItMovedOrIsACopy,
        [
            new AgentSettingChoice(Strings.ItsACopy, false, new AsyncRelayCommand(() => _owner.SettleMoveAsync(isMoved: false))),
            new AgentSettingChoice(Strings.ItMoved, false, new AsyncRelayCommand(() => _owner.SettleMoveAsync(isMoved: true))),
        ]);

    private AgentPageNote NotYours() => new(
        UseText.IsntYours(Title),
        [new Word(Strings.ItAsksEachTimeNeverStays)],
        string.Empty,
        [new AgentSettingChoice(Strings.ConnectAgainEllipsis, false, new RelayCommand(() => _owner.ConnectAgain(Agent!)))]);

    // A tool that replaced its own file while open can't be checked until it is started again, one that runs on Node.js can't be at all, and what runs under its name could be anything.
    private IEnumerable<AgentPageFact> Unproven(ConnectedAgent? agent) =>
        agent is { Presence: AgentPresence.InSession, Maker.Check: MakerCheck.Unknown, Standing: { IsChecked: true, IsAnyProgram: false } standing }
            ? [new AgentPageFact(UseText.CantTellWhoMadeTheRunning(Title) + (standing is { CanBeAnyProgram: true, Confirmed: not AgentConfirmation.No } ? $" {Strings.OrLetAnyProgram}" : string.Empty), IsWarning: true)]
            : [];

    private IEnumerable<AgentPageFact> FactsOf(AgentStanding? standing) => standing switch
    {
        null or { Confirmed: AgentConfirmation.No } => [],
        { IsAnyProgram: true } => [new AgentPageFact(UseText.AnyProgramGets(Title), IsWarning: true)],
        _ =>
        [
            .. standing is { Maker: null, IsChecked: false } ? [new AgentPageFact(UseText.NobodyCanCheck(Title))] : (IEnumerable<AgentPageFact>)[],
            .. standing.Confirmed == AgentConfirmation.NotAsked ? [new AgentPageFact(UseText.AsksIfStillYours(Title))] : (IEnumerable<AgentPageFact>)[],
        ],
    };

    private Word[] LoadWordsOf()
    {
        if (Tool?.LoadCommand is not { } command)
        {
            return [new Word(UseText.StartAgain(Title))];
        }

        var words = UseText.TypeIn(command, Title);
        var at = words.IndexOf(command, StringComparison.Ordinal);
        return [new Word(words[..at]), new Word(command, IsName: true), new Word(words[(at + command.Length)..])];
    }

    [RelayCommand]
    private void Repair() => _owner.Repair(Agent!);

    [RelayCommand]
    private void Disconnect() => _owner.Disconnect(Agent!);

    private AgentTool? Tool => _tools.Tools.FirstOrDefault(tool => tool.Id == Agent?.Tool);
}
