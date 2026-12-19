using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>An agent's request to run a command with secrets in its environment, asked every time with Allow once only (THREATS.md T-35).</summary>
internal sealed class RunApprovalViewModel : PromptViewModel
{
    internal RunApprovalViewModel(RunPrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        Title = $"Let {Agent} run this command?";
        Profile = prompt.Profile;
        Project = prompt.Project;
        Client = prompt.Client;
        Label = prompt.Label ?? "none configured";
        Program = prompt.Program;
        Command = prompt.Command;
        Directory = prompt.Directory;
        Variables =
        [
            .. prompt.Variables.Select(variable => new RunVariableRow(
                variable.Name,
                (string.Equals(variable.Field, "password", StringComparison.Ordinal) ? variable.Entry : $"{variable.Entry} · {variable.Field}")
                    + (variable.Source is { } source ? $" → {source}" : string.Empty),
                variable.ChangesHowProgramsStart)),
        ];
        Sources = string.Join(", ", Variables.Select(variable => $"{variable.Name} from {variable.Source}"));
        StartWarning = Variables.Where(variable => variable.ChangesHowProgramsStart).Select(variable => variable.Name).ToList() switch
        {
            [] => string.Empty,
            [var one] => $"{one} changes how programs start.",
            var several => $"{string.Join(", ", several)} change how programs start.",
        };
        Named = ShortCommand(prompt.Command);
        VariablesShown = Variables.Count == 0 ? "none" : string.Join(", ", Variables.Select(variable => variable.Name));
        Reason = prompt.Reason;
        Scrubbed = prompt.ReasonWasAltered ? "The reason is not what the agent sent: it was scrubbed." : string.Empty;
        Truncation = prompt.ReasonWasTruncated ? "Cut short: the full text is hashed in the audit log." : string.Empty;
    }

    /// <summary>The question.</summary>
    internal string Title { get; }

    /// <inheritdoc/>
    protected override string Asks => Title;

    /// <summary>The stage the values come from, such as dev or prod.</summary>
    internal string Profile { get; }

    /// <summary>The project the values come from.</summary>
    internal string Project { get; }

    /// <summary>Every variable's name, as its fact lists them, wrapping in the facts' box (THREATS.md T-35).</summary>
    internal string VariablesShown { get; }

    /// <summary>What the requesting client calls itself. Never proof of anything.</summary>
    internal string Client { get; }

    internal string Label { get; }

    internal string Tool { get; } = RunPrompt.ToolName;

    /// <summary>The program the command starts, resolved on this computer.</summary>
    internal string Program { get; }

    internal string Command { get; }

    internal string Directory { get; }

    internal IReadOnlyList<RunVariableRow> Variables { get; }

    /// <summary>Where each variable's value comes from, for Details.</summary>
    internal string Sources { get; }

    /// <summary>Which variables change how programs start, or nothing.</summary>
    internal string StartWarning { get; }

    internal string Reason { get; }

    /// <summary>Whose words the quote is.</summary>
    internal string SaysLabel => ApprovalViewModel.Says(Agent, Scrubbed, Truncation);

    /// <summary>The label without the agent's name, when the whole label doesn't fit.</summary>
    internal string SaysUnnamed => ApprovalViewModel.UnnamedSays(Scrubbed, Truncation);

    /// <summary>What keypaste altered or cut in the quote, or null.</summary>
    internal string? QuoteNote => ApprovalViewModel.NoteOn(Scrubbed, Truncation);

    /// <summary>The requester's words as the card shows them, sanitized, in its fixed box.</summary>
    internal string Said => Reason;

    internal string Scrubbed { get; }

    internal string Truncation { get; }

    /// <summary>The command as the question names it, cut so it never wraps a line; the facts hold all of it.</summary>
    internal string Named { get; }

    /// <summary>The longest command a question or consequence names.</summary>
    internal const int CommandLength = 24;

    /// <summary>A command as a sentence names it, cut to <see cref="CommandLength"/> characters: whatever sent it chose its length.</summary>
    internal static string ShortCommand(string command) =>
        command.Length > CommandLength ? string.Concat(command.AsSpan(0, CommandLength - 1), "\u2026") : command;

    /// <summary>A count of values in words: <c>no values</c>, <c>1 value</c>, <c>3 values</c>.</summary>
    internal static string CountOfValues(int count) => count switch
    {
        0 => "no values",
        1 => "1 value",
        _ => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{count} values"),
    };

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override string Wants => "wants to run a command";

    /// <inheritdoc/>
    internal override string Headline => Command;
}
