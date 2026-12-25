using Keypaste.Core.Clients;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>How a save the person allowed for an agent ended: that it is saved, or that it isn't and why. It holds no value.</summary>
internal sealed class SaveNoticeViewModel
{
    /// <param name="end">How it ended.</param>
    /// <param name="dismiss">Takes the notice away.</param>
    /// <param name="openKeypaste">Shows keypaste's window.</param>
    internal SaveNoticeViewModel(SaveEnd end, Action dismiss, Action openKeypaste)
    {
        End = end;
        var agent = AccessStripViewModel.Shown(end.Agent);
        Agent = agent.Length > PromptViewModel.AgentLength ? string.Concat(agent.AsSpan(0, PromptViewModel.AgentLength - 1), "…") : agent;
        DismissCommand = new RelayCommand(dismiss);
        OpenKeypasteCommand = new RelayCommand(() =>
        {
            dismiss();
            openKeypaste();
        });

        // Once the vault is locked, what was asked for is no longer said outside its own cards.
        (Title, Detail) = end switch
        {
            { Locked: true } => ("A save didn't finish", $"The vault locked first, so nothing was saved. {Agent} can ask again."),
            { Problem: { } problem } => ($"{end.Field} wasn't saved", Sentence(problem)),
            _ => ($"Saved {end.Field}", $"in {end.Where}"),
        };
    }

    internal SaveEnd End { get; }

    /// <summary>The agent it was saved for, cut as its card cut it.</summary>
    internal string Agent { get; }

    /// <summary>Its tool's mark, or null for the plain icon.</summary>
    internal string? Mark => Marks.OfTool(McpClientCatalog.Find(End.Agent)?.Id);

    internal string Title { get; }

    /// <summary>Where it is, or why it isn't.</summary>
    internal string Detail { get; }

    internal bool Saved => End.Saved;

    internal bool Failed => !Saved;

    /// <summary>What a screen reader is told, once.</summary>
    internal string Spoken => Saved ? $"{Title} {Detail}." : $"{Title}. {Detail}";

    internal RelayCommand DismissCommand { get; }

    internal RelayCommand OpenKeypasteCommand { get; }

    private static string Sentence(string words) =>
        words.Length == 0 ? words : string.Concat(words[..1].ToUpperInvariant(), words.AsSpan(1), words[^1] is '.' or '!' or '?' ? string.Empty : ".");
}
