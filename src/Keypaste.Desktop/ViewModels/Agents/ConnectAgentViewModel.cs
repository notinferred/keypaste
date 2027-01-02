using System.ComponentModel;
using Keypaste.Access;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The sheet that connects an AI tool: pick it, see exactly what that changes, then let keypaste do it or copy it. Nothing runs or is
/// written before that. Where the vault would give it more than a new tool gets, the sheet says what, and it asks each time unless the person
/// picks the same as the others. The rest is changed on its page.
/// It also repairs a connection, which takes keypaste out of the tool and adds it again and changes nothing the vault keeps, and connects
/// again an agent the person said isn't theirs, which changes nothing but that.
/// </summary>
internal sealed partial class ConnectAgentViewModel : AgentSheetViewModel, IDisposable
{
    private const string _tileGroup = "tools";
    private const string _moreGroup = "what it gets";

    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly ClipboardCountdown? _clipboard;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _closed = new();
    private AgentTool? _tool;
    private readonly string? _repaired;
    private readonly bool _isAgain;
    private bool _getsTheSame;

    /// <param name="access">What decides, and what there is to pick from.</param>
    /// <param name="tools">The tools.</param>
    /// <param name="clipboard">Where Copy puts what to type, or null for none.</param>
    /// <param name="clock">Tells the time.</param>
    /// <param name="close">Closes the sheet.</param>
    internal ConnectAgentViewModel(IAgentAccess access, IAgentTools tools, ClipboardCountdown? clipboard, TimeProvider clock, Action close)
        : base(Strings.ConnectAnAITool, close)
    {
        (_access, _tools, _clipboard, _clock) = (access, tools, clipboard, clock);
        Tiles =
        [
            .. tools.Tools.Select(tool =>
            {
                var connected = IsKnown(tool.Id);
                return new ChoiceTile("cpu", tool.Name, () => Take(tool)) { Mark = Marks.OfTool(tool.Id), IsTool = true, Group = _tileGroup, CanTake = !connected, Small = connected ? Strings.Connected : string.Empty };
            }),
            new ChoiceTile("plus", Strings.Another, () => Take(null)) { IsTool = true, Group = _tileGroup },
        ];

        Tiles.First(tile => tile.CanTake).IsTaken = true;
        _access.Changed += OnAccessChanged;
    }

    /// <summary>Repairs an agent's connection, or connects it again in the vault alone.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="tools">The tools.</param>
    /// <param name="clipboard">Where Copy puts what to type, or null for none.</param>
    /// <param name="clock">Tells the time.</param>
    /// <param name="close">Closes the sheet.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="isAgain">Whether it is connected again, since the person said that it isn't theirs.</param>
    internal ConnectAgentViewModel(IAgentAccess access, IAgentTools tools, ClipboardCountdown? clipboard, TimeProvider clock, Action close, ConnectedAgent agent, bool isAgain)
        : this(access, tools, clipboard, clock, close)
    {
        (_isAgain, _repaired) = (isAgain, isAgain ? null : agent.Name);

        // keypaste's own command gives a tool its own name, so an agent under another was set up by hand and is again.
        _tool = tools.Tools.FirstOrDefault(tool => string.Equals(tool.Id, agent.Name, StringComparison.Ordinal));
        Name = _tool?.Name ?? agent.Name;

        if (isAgain)
        {
            (Title, Mark, Icon, Step) = (UseText.ConnectToolAgain(ShownAs), Marks.OfTool(agent.Tool), "cpu", ConnectStep.Again);
            return;
        }

        Show(UseText.RepairTool(ShownAs), Marks.OfTool(agent.Tool), "cpu");
    }

    /// <summary>Takes a tool as if the person picked it, and shows its page where it still has to be set up.</summary>
    /// <param name="toolId">Its ID; one that isn't offered changes nothing.</param>
    internal void Start(string toolId)
    {
        if (_tools.Tools.FirstOrDefault(tool => string.Equals(tool.Id, toolId, StringComparison.Ordinal)) is { } tool
            && Tiles.FirstOrDefault(tile => tile.CanTake && tile.Name == tool.Name) is { } tile)
        {
            tile.IsTaken = true;

            if (!ConnectsHere)
            {
                Continue();
            }
        }
    }

    /// <summary>Goes on to connecting a tool keypaste doesn't know, by the name it gives, which the person can change.</summary>
    /// <param name="name">The name.</param>
    internal void StartNamed(string name)
    {
        Tiles[^1].IsTaken = true;
        Continue();
        Name = name;
    }

    /// <summary>The tools, and one for any other.</summary>
    internal IReadOnlyList<ChoiceTile> Tiles { get; }

    /// <summary>Where the sheet is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoosesTool), nameof(ShowsChanges), nameof(NamesIt), nameof(ShowsPlan), nameof(IsLooking), nameof(OffersCopy), nameof(OffersPrompt), nameof(ConnectsHere), nameof(HereWords), nameof(SetsUpNext), nameof(Runs), nameof(WarnsUnchecked), nameof(UncheckedWarning))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    internal partial ConnectStep Step { get; private set; }

    /// <summary>Whether it asks which tool.</summary>
    internal bool ChoosesTool => Step == ConnectStep.Tools;

    /// <summary>Whether it shows what connecting changes, or looks for it.</summary>
    internal bool ShowsChanges => Step == ConnectStep.Changes;

    /// <summary>Whether it asks for the name of a tool keypaste doesn't know.</summary>
    internal bool NamesIt => ShowsChanges && _tool is null && _repaired is null;

    /// <summary>Whether the tool taken is set up on this computer, so connecting it in this vault is all that is left.</summary>
    internal bool ConnectsHere => _isAgain || (ChoosesTool && _tool is { } tool && _access.NotConnectedHere.Contains(tool.Id, StringComparer.Ordinal));

    /// <summary>Whether the tool taken has still to be set up.</summary>
    internal bool SetsUpNext => ChoosesTool && !ConnectsHere && !IsConnected;

    /// <summary>What the vault does with a tool that is set up and not connected in it.</summary>
    internal string HereWords => _isAgain ? Strings.ConnectAgainIfItsYours : ConnectsHere ? UseText.IsSetUpNotHere(ShownAs) : string.Empty;

    /// <summary>Whether the sheet warns that nobody can check the tool, so nothing goes unasked before the person allows a run of it something. One connected already keeps what it has.</summary>
    internal bool WarnsUnchecked => _repaired is null && !IsConnected && (ConnectsHere || ShowsChanges) && !_access.CanCheckMaker(AgentName);

    /// <summary>That warning, or empty.</summary>
    internal string UncheckedWarning => WarnsUnchecked ? Strings.AsksUntilYouAllowSomething : string.Empty;

    /// <summary>Whether keypaste can run what is shown; the lines of a tool it doesn't know are its person's to add.</summary>
    internal bool Runs => ShowsChanges && _tool is not null;

    /// <summary>What the tool would get here that a new one doesn't, a line each; none where it is as new, connected already, or its name isn't known yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersMore), nameof(MoreSpoken))]
    internal partial IReadOnlyList<string> More { get; private set; } = [];

    /// <summary>Whether there is a choice of what it gets.</summary>
    internal bool OffersMore => More.Count > 0;

    /// <summary>What stands over the lines.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoreSpoken))]
    internal partial string MoreWords { get; private set; } = string.Empty;

    /// <summary>What a screen reader says as they show or change.</summary>
    internal string MoreSpoken => OffersMore ? $"{MoreWords}\n{string.Join('\n', More)}" : string.Empty;

    /// <summary>Asking each time, which is taken first, and the same as the others.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<ChoiceTile> MoreTiles { get; private set; } = [];

    /// <summary>The name its settings are kept under.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem), nameof(WarnsUnchecked), nameof(UncheckedWarning))]
    internal partial string Name { get; set; } = string.Empty;

    /// <summary>Why it can't have that name, or empty.</summary>
    internal string NameProblem => Name.Trim() is { Length: > 0 } name && (!AgentNames.IsNamed(name) || !AgentNames.IsValid(name, out _))
        ? Strings.ANameIsUpTo64CharactersWithNoQuoteOrSlash
        : string.Empty;

    /// <summary>Whether it can't have that name.</summary>
    internal bool HasNameProblem => NameProblem.Length > 0;

    /// <summary>What connecting would change, or null while it is looked for, can't be done or has no name yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPlan), nameof(IsLooking), nameof(PlanWords), nameof(PlanPath), nameof(NextWords), nameof(ConnectWords), nameof(OffersCopy), nameof(OffersPrompt))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    internal partial ToolPlan? Plan { get; private set; }

    /// <summary>Whether what connecting changes is known.</summary>
    internal bool ShowsPlan => ShowsChanges && Plan is not null;

    /// <summary>Whether the tool is being looked for.</summary>
    internal bool IsLooking => ShowsChanges && _tool is not null && Plan is null && !HasProblem;

    /// <summary>What it says meanwhile.</summary>
    internal string LookingWords => UseText.LookingFor(ShownAs);

    /// <summary>What the command or the lines do.</summary>
    internal string PlanWords => Plan switch
    {
        null => string.Empty,
        { File: { } file } => UseText.LinesAddKeypasteTo(ShownAs, file),
        { Link: { } link } => $"{(_tool is null ? Strings.AddTheseLinesToTheToolsSettings : _repaired is null ? UseText.OnlyCommandAddsKeypasteTo(ShownAs) : UseText.RemovesAndAdds(ShownAs))}\n{UseText.MakesTheLinkFirst(link)}",
        _ when _tool is null => Strings.AddTheseLinesToTheToolsSettings,
        _ when _repaired is not null => $"{UseText.RemovesAndAdds(ShownAs)} {Strings.RunItYourself}",
        _ => UseText.CommandAddsKeypasteTo(ShownAs),
    };

    /// <summary>The path <see cref="PlanWords"/> names, or null for none.</summary>
    internal string? PlanPath => Plan?.File ?? Plan?.Link;

    /// <summary>What to do afterwards, or empty.</summary>
    internal string NextWords => Plan?.Next is { } next ? UseText.Then(next) : string.Empty;

    /// <summary>Whether the command or the lines can be copied.</summary>
    internal bool OffersCopy => ShowsPlan && !IsBusy && Plan!.CanCopy;

    /// <summary>Whether a prompt can be.</summary>
    internal bool OffersPrompt => ShowsPlan && !IsBusy && _repaired is null && Plan!.Prompt is not null;

    /// <summary>What the button that connects says.</summary>
    internal string ConnectWords => Plan switch
    {
        null => Strings.Connect,
        { File: not null } => Strings.AddItForMe,
        _ => Strings.RunItForMe,
    };

    /// <inheritdoc/>
    public void Dispose()
    {
        _access.Changed -= OnAccessChanged;
        _closed.Cancel();
        _closed.Dispose();
    }

    /// <summary>The look for the tool.</summary>
    internal Task Looking { get; private set; } = Task.CompletedTask;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(IsBusy))
        {
            OnPropertyChanged(nameof(OffersCopy));
            OnPropertyChanged(nameof(OffersPrompt));
        }
        else if (e.PropertyName is nameof(HasProblem))
        {
            OnPropertyChanged(nameof(IsLooking));
            Weigh();
        }
        else if (e.PropertyName is nameof(Step) or nameof(Plan))
        {
            Weigh();
        }
    }

    private string AgentName => _repaired ?? _tool?.Id ?? Name.Trim();

    private string ShownAs => ShownName.Of(_tool?.Name ?? Name.Trim(), AgentPageViewModel.LongestName);

    private void Take(AgentTool? tool)
    {
        _tool = tool;

        foreach (var tile in Tiles)
        {
            tile.IsTaken = tile.IsTaken && tile.Name == (tool?.Name ?? Strings.Another);
        }

        TellWhatConnects();
    }

    private void TellWhatConnects()
    {
        OnPropertyChanged(nameof(ConnectsHere));
        OnPropertyChanged(nameof(SetsUpNext));
        OnPropertyChanged(nameof(HereWords));
        OnPropertyChanged(nameof(WarnsUnchecked));
        OnPropertyChanged(nameof(UncheckedWarning));
        Weigh();
    }

    private void OnAccessChanged(object? sender, EventArgs e)
    {
        foreach (var (tool, tile) in _tools.Tools.Zip(Tiles))
        {
            tile.CanTake = !IsKnown(tool.Id);
            tile.Small = tile.CanTake ? string.Empty : Strings.Connected;
        }

        TellWhatConnects();
    }

    private bool IsKnown(string agent) => _access.Agents.Any(each => string.Equals(each.Name, agent, StringComparison.Ordinal));

    // What it would get can change while the sheet is open, and the same was picked for what was shown, so it then asks each time again.
    private void Weigh()
    {
        var more = _repaired is null && (ConnectsHere || ShowsPlan) && !IsConnected ? MoreOf(_access.Current).Lines : [];
        var words = more.Count == 0 ? string.Empty : UseText.WouldGet(ShownAs, FollowsOthers);

        if (words == MoreWords && more.SequenceEqual(More, StringComparer.Ordinal))
        {
            return;
        }

        (_getsTheSame, MoreWords, More) = (false, words, more);
        MoreTiles = more.Count == 0 ? [] :
        [
            new ChoiceTile("bell", Strings.AskEachTime, () => TakeMore(false)) { Group = _moreGroup, IsTaken = true },
            new ChoiceTile("users", FollowsOthers ? Strings.SameAsYourOtherTools : Strings.SameAsAllAgents, () => TakeMore(true)) { Group = _moreGroup },
        ];
    }

    private void TakeMore(bool isTheSame)
    {
        _getsTheSame = isTheSame;

        foreach (var (index, tile) in MoreTiles.Index())
        {
            tile.IsTaken = index == (isTheSame ? 1 : 0);
        }
    }

    // A name typed for another tool can be that of one connected already, which keeps what it has.
    private bool IsConnected => !_isAgain && IsKnown(AgentName);

    // Whether any other tool gets just what all agents get, so the same as they do is true of one.
    private bool FollowsOthers => _access.Agents.Any(agent => AgentNames.IsNamed(agent.Name)
        && new AgentAccessTree(_access, Who.Agent(agent.Name), _access.Contents, _clock.GetLocalNow()).OwnCount == 0);

    private (ConnectingAccess? Access, IReadOnlyList<string> Lines) MoreOf(LinkedAccess access)
    {
        // Until the person says which vault this is, nothing set in it holds.
        if (access.MayBe.Count > 0)
        {
            return (null, []);
        }

        var now = _clock.GetLocalNow();
        var terms = AllowTerms.OfNew(AgentName, ShownAs, _access.CanCheckMaker(AgentName));
        ConnectingAccess more = new(access, Who.Agent(AgentName), _access.Contents, now);
        return (more, !more.IsMore ? [] :
        [
            .. more.Rows.Select(row => UseText.Gets(row, terms.EndWords(row, now))),
            .. more.ReadsMarked && _access.Contents.KeysNotSecret > 0 ? [UseText.ReadsMarked] : (IEnumerable<string>)[],
            .. Finds(more) is { Count: > 0 } finds ? [UseText.CanFind(finds)] : (IEnumerable<string>)[],
            .. more.Switches.Any(row => row.Kind == ScopeKind.ReadValues) ? [Strings.ReadValuesIntoTheConversation] : (IEnumerable<string>)[],
            .. more.MostTogether is { } most ? [$"{Strings.ValuesInOneRequest}: {UseText.ValuesAtOnce(most)}"] : (IEnumerable<string>)[],
        ]);
    }

    private static IReadOnlyList<string> Finds(ConnectingAccess more) =>
    [
        .. OutsideKinds.All.All(kind => more.Switches.Any(row => row.Kind == AgentScopeViewModel.SwitchOf(kind))) ? (IEnumerable<string>)[Strings.EverythingOutsideProjects]
            : OutsideKinds.All.Where(kind => more.Switches.Any(row => row.Kind == AgentScopeViewModel.SwitchOf(kind))).Select(SettingWords.Outside),
        .. more.Picks.Select(AgentScopeViewModel.PickName),
    ];

    /// <summary>Connects a tool that is set up already in this vault, and changes nothing else.</summary>
    [RelayCommand]
    private async Task ConnectHereAsync()
    {
        if (ConnectsHere && await TryAsync(ConnectInVaultAs()))
        {
            CloseCommand.Execute(null);
        }
    }

    // Taken as the button is pressed, so what changes while the tool is set up can't give it more than was shown then.
    private Func<Task<string?>> ConnectInVaultAs()
    {
        if (_repaired is not null)
        {
            return () => Task.FromResult<string?>(null);
        }

        var (name, isConnected, shown, asks) = (AgentName, IsConnected, More, OffersMore && !_getsTheSame);
        return async () => await _access.ConnectAsync(name, access =>
        {
            if (isConnected)
            {
                return access.Sentences;
            }

            var (more, lines) = MoreOf(access);
            return asks && more is not null ? more.AskEachTime() : lines.Except(shown, StringComparer.Ordinal).Any() ? null : access.Sentences;
        });
    }

    /// <summary>Goes on to what connecting changes.</summary>
    [RelayCommand]
    private void Continue() => Show(_tool is null ? Strings.ConnectAnotherTool : UseText.ConnectTool(_tool.Name), Marks.OfTool(_tool?.Id), _tool is null ? "plus" : "cpu");

    private void Show(string title, string? mark, string icon)
    {
        (Title, Mark, Icon, Step) = (title, mark, icon, ConnectStep.Changes);

        if (_tool is { } tool)
        {
            Looking = LookAsync(tool);
        }
        else
        {
            WriteLines();
        }
    }

    partial void OnNameChanged(string value)
    {
        if (ShowsChanges)
        {
            WriteLines();
        }
    }

    // What a tool set up by hand starts carries its name, so the lines come with it.
    private void WriteLines()
    {
        if (_tool is null)
        {
            (Plan, var problem) = Name.Trim().Length > 0 && !HasNameProblem ? _tools.PlanByHand(AgentName) : (null, null);
            Problem = problem ?? string.Empty;
        }
    }

    private async Task LookAsync(AgentTool tool)
    {
        var (plan, problem) = await (_repaired is null ? _tools.PlanAsync(tool) : _tools.PlanRepairAsync(tool));

        if (!_closed.IsCancellationRequested)
        {
            Plan = plan;

            if (problem is not null)
            {
                Problem = problem;
            }
        }
    }

    private bool CanConnect() => Runs && Plan is not null;

    /// <summary>Connects it, by what the sheet shows.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (_tool is not { } tool || Plan is not { } plan)
        {
            return;
        }

        var connect = ConnectInVaultAs();

        if (!await TryAsync(() => SetUpAsync(plan, connect)))
        {
            // What ran may have changed what is left to do, so it is worked out again before the next try.
            if (!_closed.IsCancellationRequested)
            {
                await LookAsync(tool);
            }
        }
        else
        {
            CloseCommand.Execute(null);
        }
    }

    // Asked before the tool is touched: one set up for a vault that can't keep the connection would get nothing there.
    private string? WhyNotConnected => _repaired is null ? _access.WhyNotKept : null;

    // Connected in the vault as soon as the tool holds keypaste, whatever the check finds, since the check mends nothing.
    private async Task<string?> SetUpAsync(ToolPlan plan, Func<Task<string?>> connect) =>
        WhyNotConnected ?? await plan.RunAsync() ?? await connect() ?? await plan.CheckAsync();

    /// <summary>Copies the command or the lines, for the person to run or add.</summary>
    [RelayCommand]
    private Task CopyLinesAsync() => Plan is { } plan ? HandOverAsync(plan, plan.Lines) : Task.CompletedTask;

    /// <summary>Copies what to paste into the tool.</summary>
    [RelayCommand]
    private Task CopyPromptAsync() => Plan is { Prompt: { } prompt } plan ? HandOverAsync(plan, prompt) : Task.CompletedTask;

    private async Task HandOverAsync(ToolPlan plan, string text)
    {
        var connect = ConnectInVaultAs();

        if (_clipboard is not null && await TryAsync(() => PrepareAsync(plan, connect)))
        {
            await _clipboard.CopyPlainAsync(text, Strings.Copied);
            CloseCommand.Execute(null);
        }
    }

    // What is copied sets the tool up out of the app's sight, so what only keypaste can do comes first: the link the lines start, and connecting it in the vault.
    private async Task<string?> PrepareAsync(ToolPlan plan, Func<Task<string?>> connect) =>
        WhyNotConnected ?? (_tool is null ? await plan.RunAsync() : null) ?? await connect();
}
