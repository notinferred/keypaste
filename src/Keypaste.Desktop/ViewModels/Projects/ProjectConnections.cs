using Keypaste.Core.Processes;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What the window connects every project it opens to, given when Projects is made, since the first project opens with it.</summary>
internal sealed record ProjectConnections
{
    internal DesktopPreferences? GeneratorPreferences { get; init; }

    /// <summary>What agents did lately, which marks the variables they received; null for a vault they don't reach.</summary>
    internal EntryActivitySource? Activity { get; init; }

    /// <summary>Told once a run command is copied, so the window can offer to link the <c>keypaste</c> it runs; none tells nobody.</summary>
    internal Action? RunCommandCopied { get; init; }

    internal Func<bool> ShellHookNeedsLink { get; init; } = () => false;

    /// <summary>Terminals' grants to load a project's stage, or any of it for null, found while it still has the name they were given under; running the result ends them once it is renamed or gone.</summary>
    internal Func<string, string?, Action>? TerminalGrantsOf { get; init; }

    /// <summary>Says an outcome in the window's toast with a button that takes it back; none says it without one.</summary>
    internal Action<string, ToastAction>? OfferUndo { get; init; }

    /// <summary>Told when that button takes a change back after its project was left, so the screen now in view shows it; none tells nobody.</summary>
    internal Action? UndoneElsewhere { get; init; }

    /// <summary>How the window asks "Discard …?" before something loses what was typed: the draft, what discards it, then what keeps it; none to lose it unasked.</summary>
    internal Action<string, Action, Action?>? AskDiscard { get; init; }

    /// <summary>What a project's folder asks git through, for a test to answer in its place; null for git itself.</summary>
    internal IProcessRunner? FolderGit { get; init; }
}
