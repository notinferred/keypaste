using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>A runner's request for a project's env set, in front of the person at this desktop, answered once or for every later run like it.</summary>
internal sealed class EnvApprovalViewModel : PromptViewModel
{
    private readonly bool _isPersons;

    internal EnvApprovalViewModel(EnvReleasePrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        Profile = prompt.Profile;
        _isPersons = prompt.RemembersApp is not null;
        AskedBy = prompt.Requester ?? string.Empty;
        Values = RunApprovalViewModel.CountOfValues(prompt.Keys.Count);
        Named = RunApprovalViewModel.ShortCommand(prompt.Command);
        Keys = [.. prompt.KeyEntries.Select(named => new EnvApprovalKey(named.Key, named.Entry))];
        Entries = string.Join(", ", prompt.NamedEntries);
        FileLines = string.Join(Environment.NewLine, prompt.FileLines);
        ProjectLine = prompt.ReleasedFrom is { } from ? $"{prompt.Project} \u00b7 in {from}" : prompt.Project;
        Command = prompt.Command;
        Directory = prompt.Directory;
        Scrubbed = prompt.CommandWasAltered || prompt.DirectoryWasAltered
            ? "Characters that cannot be shown were scrubbed from the command or directory."
            : string.Empty;
    }

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => true;

    /// <summary>The command as the question and the consequence name it, cut so it never wraps a line; the block holds all of it.</summary>
    internal string Named { get; }

    /// <summary>How many values the command gets, in words: <c>3 values</c>.</summary>
    internal string Values { get; }

    /// <inheritdoc/>
    protected override string Asks => $"Run {Command} with {Values}?";

    /// <summary>The project, and the vault its values come from when that is not the vault the request named.</summary>
    internal string ProjectLine { get; }

    /// <summary>The stage the set belongs to, such as dev or prod.</summary>
    internal string Profile { get; }

    /// <summary>Who asks when it is not the person's own run; empty otherwise.</summary>
    internal string AskedBy { get; }

    internal IReadOnlyList<EnvApprovalKey> Keys { get; }

    internal bool HasNoKeys => Keys.Count == 0;

    /// <summary>The items the values come from, for Details.</summary>
    internal string Entries { get; }

    internal string FileLines { get; }

    internal string Command { get; }

    internal string Directory { get; }

    internal string Scrubbed { get; }

    /// <summary>What allowing does, in one plain line.</summary>
    internal string Consequence => $"{Named} gets {Values} in its environment.";

    /// <summary>That the command is the runner's claim, on its own line.</summary>
    internal string Warning { get; } = "keypaste can't check the command.";

    /// <inheritdoc/>
    internal override bool OffersAlways => _isPersons;

    /// <summary>The person's own run is remembered by plain Allow, so <see cref="OnceLabel"/> says what the other allow keeps.</summary>
    internal override string AlwaysLabel => "Allow";

    /// <summary>The answer for this run alone.</summary>
    internal string OnceLabel => _isPersons ? "Only this time" : "Allow once";

    /// <inheritdoc/>
    internal override string AlwaysLine => _isPersons ? "Asked once for this app and folder" : string.Empty;

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override string Wants => "wants a project's values";

    /// <inheritdoc/>
    internal override string Headline => Named;
}
