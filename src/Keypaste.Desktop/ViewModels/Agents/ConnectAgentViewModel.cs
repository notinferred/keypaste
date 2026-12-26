using System.ComponentModel;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The sheet that connects an AI tool: pick it, see exactly what that changes, then let keypaste do it or copy it. Nothing runs or is
/// written before that. What it can see and use starts as it is for every agent and is changed on its page, so nothing is asked here.
/// It also repairs a connection, which takes keypaste out of the tool and adds it again and changes nothing the vault keeps.
/// </summary>
internal sealed partial class ConnectAgentViewModel : AgentSheetViewModel, IDisposable
{
    private const string _tileGroup = "tools";

    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly ClipboardCountdown? _clipboard;
    private readonly CancellationTokenSource _closed = new();
    private AgentTool? _tool;
    private readonly string? _repaired;

    /// <param name="access">What decides, and what there is to pick from.</param>
    /// <param name="tools">The tools.</param>
    /// <param name="clipboard">Where Copy puts what to type, or null for none.</param>
    /// <param name="close">Closes the sheet.</param>
    internal ConnectAgentViewModel(IAgentAccess access, IAgentTools tools, ClipboardCountdown? clipboard, Action close)
        : base(Strings.ConnectAnAITool, close)
    {
        (_access, _tools, _clipboard) = (access, tools, clipboard);
        Tiles =
        [
            .. tools.Tools.Select(tool =>
            {
                var connected = access.Agents.Any(agent => string.Equals(agent.Name, tool.Id, StringComparison.Ordinal));
                return new ChoiceTile("cpu", tool.Name, () => Take(tool)) { Mark = Marks.OfTool(tool.Id), IsTool = true, Group = _tileGroup, CanTake = !connected, Small = connected ? Strings.Connected : string.Empty };
            }),
            new ChoiceTile("plus", Strings.Another, () => Take(null)) { IsTool = true, Group = _tileGroup },
        ];

        Tiles.First(tile => tile.CanTake).IsTaken = true;
    }

    /// <summary>Repairs an agent's connection.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="tools">The tools.</param>
    /// <param name="clipboard">Where Copy puts what to type, or null for none.</param>
    /// <param name="close">Closes the sheet.</param>
    /// <param name="agent">The agent.</param>
    internal ConnectAgentViewModel(IAgentAccess access, IAgentTools tools, ClipboardCountdown? clipboard, Action close, ConnectedAgent agent)
        : this(access, tools, clipboard, close)
    {
        _repaired = agent.Name;

        // keypaste's own command gives a tool its own name, so an agent under another was set up by hand and is again.
        _tool = tools.Tools.FirstOrDefault(tool => string.Equals(tool.Id, agent.Name, StringComparison.Ordinal));
        Name = _tool?.Name ?? agent.Name;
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

    /// <summary>The tools, and one for any other.</summary>
    internal IReadOnlyList<ChoiceTile> Tiles { get; }

    /// <summary>Where the sheet is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoosesTool), nameof(ShowsChanges), nameof(NamesIt), nameof(ShowsPlan), nameof(IsLooking), nameof(OffersCopy), nameof(OffersPrompt), nameof(ConnectsHere), nameof(SetsUpNext), nameof(Runs))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    internal partial ConnectStep Step { get; private set; }

    /// <summary>Whether it asks which tool.</summary>
    internal bool ChoosesTool => Step == ConnectStep.Tools;

    /// <summary>Whether it shows what connecting changes, or looks for it.</summary>
    internal bool ShowsChanges => Step == ConnectStep.Changes;

    /// <summary>Whether it asks for the name of a tool keypaste doesn't know.</summary>
    internal bool NamesIt => ShowsChanges && _tool is null && _repaired is null;

    /// <summary>Whether the tool taken is set up on this computer, so connecting it in this vault is all that is left.</summary>
    internal bool ConnectsHere => ChoosesTool && _tool is { } tool && _access.NotConnectedHere.Contains(tool.Id, StringComparer.Ordinal);

    /// <summary>Whether the tool taken has still to be set up.</summary>
    internal bool SetsUpNext => ChoosesTool && !ConnectsHere;

    /// <summary>What the vault does with a tool that is set up and not connected in it.</summary>
    internal string HereWords => ConnectsHere ? UseText.IsSetUpNotHere(ShownAs) : string.Empty;

    /// <summary>Whether keypaste can run what is shown; the lines of a tool it doesn't know are its person's to add.</summary>
    internal bool Runs => ShowsChanges && _tool is not null;

    /// <summary>The name its settings are kept under.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem))]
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

    private string AgentName => _repaired ?? _tool?.Id ?? Name.Trim();

    private string ShownAs => ShownName.Of(_tool?.Name ?? Name.Trim(), AgentPageViewModel.LongestName);

    private void Take(AgentTool? tool)
    {
        _tool = tool;

        foreach (var tile in Tiles)
        {
            tile.IsTaken = tile.IsTaken && tile.Name == (tool?.Name ?? Strings.Another);
        }

        OnPropertyChanged(nameof(ConnectsHere));
        OnPropertyChanged(nameof(SetsUpNext));
        OnPropertyChanged(nameof(HereWords));
    }

    /// <summary>Connects a tool that is set up already in this vault, and changes nothing else.</summary>
    [RelayCommand]
    private async Task ConnectHereAsync()
    {
        if (ConnectsHere && await TryAsync(ConnectInVaultAsync))
        {
            CloseCommand.Execute(null);
        }
    }

    private async Task<string?> ConnectInVaultAsync() => await _access.ConnectAsync(AgentName, access => access.Sentences);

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

        if (!await TryAsync(() => SetUpAsync(plan)))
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
    private async Task<string?> SetUpAsync(ToolPlan plan) =>
        WhyNotConnected ?? await plan.RunAsync() ?? (_repaired is null ? await ConnectInVaultAsync() : null) ?? await plan.CheckAsync();

    /// <summary>Copies the command or the lines, for the person to run or add.</summary>
    [RelayCommand]
    private Task CopyLinesAsync() => Plan is { } plan ? HandOverAsync(plan, plan.Lines) : Task.CompletedTask;

    /// <summary>Copies what to paste into the tool.</summary>
    [RelayCommand]
    private Task CopyPromptAsync() => Plan is { Prompt: { } prompt } plan ? HandOverAsync(plan, prompt) : Task.CompletedTask;

    private async Task HandOverAsync(ToolPlan plan, string text)
    {
        if (_clipboard is not null && await TryAsync(() => PrepareAsync(plan)))
        {
            await _clipboard.CopyPlainAsync(text, Strings.Copied);
            CloseCommand.Execute(null);
        }
    }

    // What is copied sets the tool up out of the app's sight, so what only keypaste can do comes first: the link the lines start, and connecting it in the vault.
    private async Task<string?> PrepareAsync(ToolPlan plan) =>
        WhyNotConnected ?? (_tool is null ? await plan.RunAsync() : null) ?? (_repaired is null ? await ConnectInVaultAsync() : null);
}
