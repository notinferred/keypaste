using Keypaste.Core.Agents;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The sheet that disconnects an agent: what ends, what stays and exactly what leaves its tool's settings. Nothing changes before the press;
/// then what it may do without asking ends first, so it has even where its tool's settings can't be changed.
/// </summary>
internal sealed partial class DisconnectSheetViewModel : AgentSheetViewModel
{
    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly ClipboardCountdown? _clipboard;
    private readonly ConnectedAgent _agent;
    private readonly AgentTool? _tool;

    /// <param name="access">What decides, and ends what the agent may do.</param>
    /// <param name="tools">The tools.</param>
    /// <param name="clipboard">Where Copy puts what to run, or null for none.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="close">Closes the sheet.</param>
    internal DisconnectSheetViewModel(IAgentAccess access, IAgentTools tools, ClipboardCountdown? clipboard, ConnectedAgent agent, Action close)
        : base(UseText.DisconnectAsked(ShownName.Of(agent.Title, AgentPageViewModel.LongestName)), close)
    {
        (_access, _tools, _clipboard, _agent) = (access, tools, clipboard, agent);
        (Mark, Icon) = (Marks.OfTool(agent.Tool), "cpu");
        _tool = tools.Tools.FirstOrDefault(tool => string.Equals(tool.Id, agent.Tool, StringComparison.Ordinal));
        Looking = LookAsync();
    }

    /// <summary>What leaves the tool's settings, or null while it is looked for or where there is nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemoval), nameof(Command), nameof(HasCommand), nameof(Files), nameof(HasFiles), nameof(OffersCopy))]
    internal partial ToolRemoval? Removal { get; private set; }

    /// <summary>Whether something leaves the tool's settings.</summary>
    internal bool HasRemoval => Removal is not null;

    /// <summary>The tool's own command, or empty.</summary>
    internal string Command => Removal?.Command ?? string.Empty;

    /// <summary>Whether the tool has one.</summary>
    internal bool HasCommand => Command.Length > 0;

    /// <summary>What leaves which files, each line marked as removed.</summary>
    internal IReadOnlyList<RemovedLines> Files => Removal is not { } removal ? [] :
        [.. removal.Files.Select(file => file with { Lines = string.Join('\n', file.Lines.Split('\n').Select(line => $"- {line}".TrimEnd())) })];

    /// <summary>Whether something leaves a file.</summary>
    internal bool HasFiles => Files.Count > 0;

    /// <summary>Whether what it shows can be copied.</summary>
    internal bool OffersCopy => Removal is { CanCopy: true };

    /// <summary>Whether the tool's settings are being looked at.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    internal partial bool IsLooking { get; private set; }

    /// <summary>The look at the tool's settings.</summary>
    internal Task Looking { get; private set; }

    private async Task LookAsync()
    {
        if (_tool is { } tool)
        {
            IsLooking = true;
            (Removal, var problem) = await _tools.PlanRemovalAsync(tool);
            IsLooking = false;

            if (problem is not null)
            {
                Problem = problem;
            }
        }
    }

    /// <summary>Copies what the sheet shows: the command, then each file with the lines that leave it.</summary>
    [RelayCommand]
    private async Task CopyAsync()
    {
        if (_clipboard is not null && Removal is { } removal)
        {
            await _clipboard.CopyPlainAsync(string.Join("\n\n", new[] { Command }.Concat(removal.Files.Select(file => $"{file.File}\n{file.Lines}")).Where(part => part.Length > 0)), Strings.Copied);
        }
    }

    private bool CanRemove() => !IsLooking;

    /// <summary>Ends what the agent may do without asking, then takes keypaste out of the tool.</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync()
    {
        if (await TryAsync(async () => await _access.DisconnectAsync(_agent.Name) ?? (Removal is { } removal ? await removal.RunAsync() : null)))
        {
            CloseCommand.Execute(null);
            return;
        }

        // What ran may have changed what is left to take out, so it is worked out again before the next try.
        Looking = LookAsync();
        await Looking;
    }
}
