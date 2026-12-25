using System.ComponentModel;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The sheet that connects an AI tool: pick it, see exactly what that changes and choose what it can see, then let keypaste do it or copy
/// it. Nothing runs or is written before that. What it may use starts as it is for every agent, so nothing else is asked here. What it can
/// see is kept before the tool gets keypaste, copied or not, so it never starts with more.
/// </summary>
internal sealed partial class ConnectAgentViewModel : AgentSheetViewModel, IDisposable
{
    private const string _tileGroup = "tools";

    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly ClipboardCountdown? _clipboard;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _closed = new();
    private AgentTool? _tool;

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
                var connected = access.Agents.Any(agent => string.Equals(agent.Name, tool.Id, StringComparison.Ordinal));
                return new ChoiceTile("cpu", tool.Name, () => Take(tool)) { Mark = Marks.OfTool(tool.Id), IsTool = true, Group = _tileGroup, CanTake = !connected, Small = connected ? Strings.Connected : string.Empty };
            }),
            new ChoiceTile("plus", Strings.Another, () => Take(null)) { IsTool = true, Group = _tileGroup },
        ];

        Picker = new SeenPickerViewModel(access.Holds, SeenChoice.Of(access.Current, Who.AllAgents));
        Tiles.First(tile => tile.CanTake).IsTaken = true;
        access.Changed += OnAccessChanged;
    }

    /// <summary>The tools, and one for any other.</summary>
    internal IReadOnlyList<ChoiceTile> Tiles { get; }

    /// <summary>What it can see.</summary>
    internal SeenPickerViewModel Picker { get; }

    /// <summary>Where the sheet is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoosesTool), nameof(ChoosesSight), nameof(Loads), nameof(NamesIt), nameof(StartsAsAll), nameof(ShowsLines), nameof(WaitWords), nameof(ShowsPlan), nameof(IsLooking), nameof(OffersCopy), nameof(OffersPrompt))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    internal partial ConnectStep Step { get; private set; }

    /// <summary>Whether it asks which tool.</summary>
    internal bool ChoosesTool => Step == ConnectStep.Tools;

    /// <summary>Whether it asks what the tool can see.</summary>
    internal bool ChoosesSight => Step == ConnectStep.See;

    /// <summary>Whether the tool is set up and has still to load keypaste.</summary>
    internal bool Loads => Step == ConnectStep.Load;

    /// <summary>Whether it asks for the name of a tool keypaste doesn't know.</summary>
    internal bool NamesIt => ChoosesSight && _tool is null;

    /// <summary>Whether another agent is connected, whose settings this one starts with.</summary>
    internal bool StartsAsAll => ChoosesSight && _access.Agents.Count > 0;

    /// <summary>The name its settings are kept under.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    internal partial string Name { get; set; } = string.Empty;

    /// <summary>Why it can't have that name, or empty.</summary>
    internal string NameProblem => Name.Trim() is { Length: > 0 } name && (!AgentNames.IsNamed(name) || !AgentNames.IsValid(name, out _))
        ? Strings.ANameIsUpTo64CharactersWithNoQuoteOrSlash
        : string.Empty;

    /// <summary>Whether it can't have that name.</summary>
    internal bool HasNameProblem => NameProblem.Length > 0;

    /// <summary>What connecting would change, or null while it is looked for, can't be done or is done by hand.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPlan), nameof(IsLooking), nameof(PlanWords), nameof(GoesInAFile), nameof(NextWords), nameof(CantCopy), nameof(ConnectWords), nameof(OffersCopy), nameof(OffersPrompt))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    internal partial ToolPlan? Plan { get; private set; }

    /// <summary>Whether it shows what connecting changes.</summary>
    internal bool ShowsPlan => ChoosesSight && Plan is not null;

    /// <summary>Whether the tool is being looked for.</summary>
    internal bool IsLooking => ChoosesSight && _tool is not null && Plan is null && !HasProblem;

    /// <summary>What it says meanwhile.</summary>
    internal string LookingWords => UseText.LookingFor(ShownAs);

    /// <summary>What the command or the lines do.</summary>
    internal string PlanWords => Plan switch
    {
        null => string.Empty,
        { File: { } file } => UseText.LinesAddKeypasteTo(ShownAs, file),
        _ => UseText.CommandAddsKeypasteTo(ShownAs),
    };

    /// <summary>Whether it adds lines to a file rather than running a command.</summary>
    internal bool GoesInAFile => Plan?.File is not null;

    /// <summary>What to do afterwards, or empty.</summary>
    internal string NextWords => Plan?.Next is { } next ? UseText.Then(next) : string.Empty;

    /// <summary>Why there is nothing to copy, or no prompt, or empty.</summary>
    internal string CantCopy => Plan switch
    {
        { CopyProblem: { } problem } => problem,
        { Prompt: null } => UseText.CantSetItselfUp(ShownAs),
        _ => string.Empty,
    };

    /// <summary>Whether the command or the lines can be copied.</summary>
    internal bool OffersCopy => ShowsPlan && !IsBusy && Plan!.CopyProblem is null;

    /// <summary>Whether a prompt can be.</summary>
    internal bool OffersPrompt => ShowsPlan && !IsBusy && Plan!.Prompt is not null;

    /// <summary>Whether connecting also stops the tool's own question; off until the person ticks it.</summary>
    [ObservableProperty]
    internal partial bool StopsOwnQuestion { get; set; }

    /// <summary>What the button that connects says.</summary>
    internal string ConnectWords => Plan switch
    {
        null => Strings.Connect,
        { File: not null } => Strings.AddItForMe,
        _ => Strings.RunItForMe,
    };

    /// <summary>What to do with <see cref="Lines"/>.</summary>
    [ObservableProperty]
    internal partial string LoadWords { get; private set; } = string.Empty;

    /// <summary>What to type in the tool, what was copied, or what to add to a tool set up by hand; empty for nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLines))]
    internal partial string Lines { get; private set; } = string.Empty;

    /// <summary>Why the tool still asks its own question although that was to stop, or empty.</summary>
    [ObservableProperty]
    internal partial string QuestionLeft { get; private set; } = string.Empty;

    /// <summary>Whether there is something to type or add.</summary>
    internal bool ShowsLines => Loads && Lines.Length > 0;

    /// <summary>Whether the tool has loaded keypaste.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitWords), nameof(Waits))]
    internal partial bool HasLoaded { get; private set; }

    /// <summary>Whether it still waits for the tool.</summary>
    internal bool Waits => !HasLoaded;

    /// <summary>The wait for the tool, or its end.</summary>
    internal string WaitWords => HasLoaded ? UseText.HasLoaded(ShownAs) : UseText.WaitingFor(ShownAs);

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
        }
    }

    private string AgentName => _tool?.Id ?? Name.Trim();

    private string ShownAs => ShownName.Of(_tool?.Name ?? Name.Trim(), AgentPageViewModel.LongestName);

    private void Take(AgentTool? tool)
    {
        _tool = tool;

        foreach (var tile in Tiles)
        {
            tile.IsTaken = tile.IsTaken && tile.Name == (tool?.Name ?? Strings.Another);
        }
    }

    /// <summary>Goes on to what the tool can see.</summary>
    [RelayCommand]
    private void Continue()
    {
        Title = _tool is null ? Strings.ConnectAnotherTool : UseText.ConnectTool(_tool.Name);
        Mark = Marks.OfTool(_tool?.Id);
        Icon = "cpu";
        Step = ConnectStep.See;
        Looking = _tool is { } tool ? LookAsync(tool) : Task.CompletedTask;
    }

    private async Task LookAsync(AgentTool tool)
    {
        var (plan, problem) = await _tools.PlanAsync(tool);

        if (!_closed.IsCancellationRequested)
        {
            Plan = plan;

            if (problem is not null)
            {
                Problem = problem;
            }
        }
    }

    private bool CanConnect() => ChoosesSight && (_tool is null ? Name.Trim().Length > 0 && !HasNameProblem : Plan is not null);

    /// <summary>Connects it, by what the sheet shows.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (!await TryAsync(SetUpAsync))
        {
            // What ran may have changed what is left to do, so it is worked out again before the next try.
            if (_tool is { } tool && !_closed.IsCancellationRequested)
            {
                await LookAsync(tool);
            }

            return;
        }

        Title = UseText.IsSetUp(ShownAs);
        Await(
            _tool is null ? _tools.LinesFor(AgentName) : _tool.LoadCommand ?? string.Empty,
            _tool switch
            {
                null => UseText.AddTheseTo(ShownAs),
                { LoadCommand: null } => UseText.StartAgain(ShownAs),
                _ => UseText.TypeThisIn(ShownAs),
            });
    }

    /// <summary>Copies the command or the lines, for the person to run or add.</summary>
    [RelayCommand]
    private Task CopyLinesAsync() => Plan is { } plan
        ? HandOverAsync(plan.Lines, plan.File is { } file ? UseText.AddTheseLinesIn(file) : Strings.RunThisInATerminal)
        : Task.CompletedTask;

    /// <summary>Copies what to paste into the tool.</summary>
    [RelayCommand]
    private Task CopyPromptAsync() => Plan?.Prompt is { } prompt ? HandOverAsync(prompt, UseText.PasteThisInto(ShownAs)) : Task.CompletedTask;

    private async Task HandOverAsync(string text, string words)
    {
        if (_clipboard is null || !await TryAsync(KeepSightAsync))
        {
            return;
        }

        await _clipboard.CopyPlainAsync(text, Strings.Copied);
        Await(text, $"{words} {NextWords}".TrimEnd());
    }

    private void Await(string lines, string words)
    {
        (Lines, LoadWords) = (lines, words);
        Step = ConnectStep.Load;
        OnAccessChanged(this, EventArgs.Empty);
    }

    private async Task<string?> SetUpAsync()
    {
        if (await KeepSightAsync() is { } problem)
        {
            return problem;
        }

        if (Plan is not { } plan)
        {
            return null;
        }

        var done = await plan.RunAsync(StopsOwnQuestion && plan.OwnQuestion is not null);
        QuestionLeft = done.QuestionLeft is { } why ? UseText.StillAsksToo(ShownAs, why) : string.Empty;
        return done.Problem;
    }

    private async Task<string?> KeepSightAsync()
    {
        var who = Who.Agent(AgentName);
        var isFirst = _access.Agents.All(agent => string.Equals(agent.Name, AgentName, StringComparison.Ordinal));
        AgentAccessPage page = new(_access, who, isFirst, _clock.GetLocalNow(), _ => null);
        var chosen = Picker.Choice;
        return await _access.ConnectAsync(AgentName, SeenChoice.Of(_access.Current, who).IsSame(chosen) ? access => access.Sentences : page.See(chosen));
    }

    private void OnAccessChanged(object? sender, EventArgs e) =>
        HasLoaded = Loads && _access.Agents.Any(agent => string.Equals(agent.Name, AgentName, StringComparison.Ordinal) && agent.Presence == AgentPresence.InSession);

    /// <summary>Copies what to type or add.</summary>
    [RelayCommand]
    private async Task CopyAsync()
    {
        if (_clipboard is not null)
        {
            await _clipboard.CopyPlainAsync(Lines, _tool is null ? Strings.ConfigurationCopied : Strings.Copied);
        }
    }
}
