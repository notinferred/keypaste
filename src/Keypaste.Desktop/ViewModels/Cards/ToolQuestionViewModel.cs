using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using ToolQuestion = Keypaste.Core.Approval.ToolQuestion;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>The question whether a tool that was connected by its name alone is still the person's, asked for each tool and vault until it is answered.</summary>
/// <remarks>
/// Neither answer is safe by itself, since a yes keeps what the tool was allowed and a no ends it for good. So both wait for the card as an
/// allow does (<see cref="PromptViewModel"/>), and Escape, like closing the card, answers nothing.
/// </remarks>
internal sealed class ToolQuestionViewModel : PromptViewModel
{
    private readonly ToolQuestion _question;

    /// <param name="question">The question.</param>
    internal ToolQuestionViewModel(ToolQuestion question)
        : base(new RequesterIdentity((question ?? throw new ArgumentNullException(nameof(question))).Agent, null))
    {
        _question = question;
        NoCommand = new RelayCommand(SayNo, () => !IsAnswered);

        // Two long names can start alike, so one the title cuts is whole in Details, which is then open.
        DetailsOpen = IsTitleCut;
    }

    private const int _pathLength = 200;

    private bool IsTitleCut => _question.Agent.Contains('…', StringComparison.Ordinal);

    /// <summary>Answers that it isn't, which ends what it was allowed.</summary>
    internal RelayCommand NoCommand { get; }

    /// <summary>What it asks.</summary>
    internal string Question => $"Is this still your {_question.Agent}?";

    /// <summary>Whether its maker signed it, the one case where Yes is drawn as the answer to expect.</summary>
    internal bool IsSigned => _question.Yes == ToolYes.ToItsMaker;

    /// <summary>What is known of who made it, and what a yes does.</summary>
    internal string YesWords => _question.Yes switch
    {
        ToolYes.ToItsMaker => "Its settings stay if you say yes.",
        ToolYes.ToThisRun when _question.Runs > 1 => $"keypaste can’t check who made it, and {UseText.Count(_question.Runs)} runs of it are open. If you say yes, only the one that asks keeps its settings, until it quits. What you set to Never stays after that.",
        ToolYes.ToThisRun => "keypaste can’t check who made it. If you say yes, its settings stay until it quits. What you set to Never stays after that.",
        _ => "keypaste can’t check who made it, or tell when it quits. If you say yes, it goes on asking each time. What you set to Never stays.",
    };

    /// <summary>What a no does.</summary>
    public const string NoWords = "What it may do without asking ends, and it asks each time. What it can see, every Never and every limit stay.";

    /// <summary>The vault whose settings it is about, or empty where none is told.</summary>
    internal string VaultWords => Vault is { } vault ? $"In your vault {ShownName.Of(vault, _pathLength)}." : string.Empty;

    /// <summary>Whether it says which vault.</summary>
    internal bool NamesVault => Vault is not null;

    /// <summary>What Details holds.</summary>
    internal IReadOnlyList<AskFact> Facts =>
    [
        .. IsTitleCut || CutsName ? [new AskFact("Name", [new Word(IsTitleCut ? ShownName.Of(_question.Name, AgentNames.MaximumLength) : _question.Agent)])] : (IEnumerable<AskFact>)[],
        new AskFact("Made by", [new Word(IsSigned ? _question.Maker.Name : "Not known")]),
        .. _question.Program is { Length: > 0 } program ? [new AskFact("Program", [new Word(ShownName.Of(program, _pathLength), IsName: true), new Word(ProcessNumber)])] : (IEnumerable<AskFact>)[],
        .. _question.Folder is { Length: > 0 } folder ? [new AskFact("Folder", [new Word(ShownName.Of(folder, _pathLength), IsName: true)])] : (IEnumerable<AskFact>)[],
        new AskFact("Without asking", [new Word(WithoutAsking)]),
    ];

    // It tells two runs of one program apart, and stays on one line.
    private string ProcessNumber => _question.Pid is { } pid ? string.Create(CultureInfo.InvariantCulture, $" ·\u00a0pid\u00a0{pid}") : string.Empty;

    private string WithoutAsking => (_question.Allows, _question.SharedAllows) switch
    {
        (0, 0) => "Nothing",
        (var own, 0) => Settings(own),
        (0, var shared) => $"{Settings(shared)} for all agents",
        var (own, shared) => $"{Settings(own)}, and {UseText.Count(shared)} for all agents",
    };

    private static string Settings(int count) => count == 1 ? "1 setting" : $"{UseText.Count(count)} settings";

    /// <inheritdoc/>
    internal override string? Mark => Marks.OfTool(_question.Tool);

    /// <summary>What is said of it under its name, on a line of its own so no name or place in the line cuts it.</summary>
    internal string About => IsSigned ? _question.Maker.Words : AgentMaker.Unknown.Words;

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override bool StaysOnceEnded => false;

    /// <inheritdoc/>
    internal override string RequesterExplained => IsSigned
        ? $"{_question.Maker.Words}, as this computer says of the program that asks."
        : "The name this AI tool was connected under. Another program on this computer could use the same name.";

    /// <inheritdoc/>
    protected override ApprovalAnswer WithoutAnAnswer => ApprovalAnswer.Cancelled;

    /// <inheritdoc/>
    protected override string Asks => $"{_question.Agent}: {About.TrimEnd('.')}. {YesWords} If you say no: {NoWords} {Question}";

    /// <inheritdoc/>
    protected override string TimeSaid(string limit) => "If you don’t answer, keypaste asks again later.";

    /// <inheritdoc/>
    internal override string Wants => string.Empty;

    /// <inheritdoc/>
    internal override bool IsAllow(ICommand? command) => base.IsAllow(command) || (command is not null && command == NoCommand);

    /// <inheritdoc/>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName == nameof(CutsName))
        {
            OnPropertyChanged(nameof(Facts));
        }
    }

    /// <inheritdoc/>
    protected override void OnAllowsChanged() => NoCommand.NotifyCanExecuteChanged();

    /// <summary>What the person said, by how the card ended.</summary>
    /// <param name="answer">The card's answer.</param>
    internal static ToolAnswer Said(ApprovalAnswer answer) => answer switch
    {
        ApprovalAnswer.ApprovedOnce => ToolAnswer.Yes,
        ApprovalAnswer.Denied => ToolAnswer.No,
        _ => ToolAnswer.Unanswered,
    };

    private void SayNo()
    {
        if (InFrontToAllow())
        {
            Decide(ApprovalAnswer.Denied);
        }
    }
}
