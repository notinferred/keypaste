using Keypaste.Core.Approval;

namespace Keypaste.App.ViewModels;

/// <summary>A shell's request to load a project's stage, in front of the person at this desktop: Deny or Allow in this terminal, answered once.</summary>
/// <remarks>In an editor's terminal Return does not allow, so a key an agent types there can only refuse.</remarks>
internal sealed class ShellApprovalViewModel : PromptViewModel
{
    internal ShellApprovalViewModel(ShellLoadPrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        Project = prompt.Project;
        Stage = prompt.Stage;
        Values = RunApprovalViewModel.CountOfValues(prompt.Keys.Count);
        Keys = [.. prompt.Keys.Select((key, i) => new EnvApprovalKey(key, i < prompt.Entries.Count ? prompt.Entries[i] : string.Empty))];
        Entries = string.Join(", ", prompt.Entries.Where(entry => entry.Length > 0).Distinct(StringComparer.Ordinal));
        FileLines = string.Join(Environment.NewLine, prompt.FileLines);
        ProjectLine = prompt.ReleasedFrom is { } from ? $"{prompt.Project} \u00b7 in {from}" : prompt.Project;
        Directory = prompt.Directory;
        Shell = prompt.App is { } app ? $"{prompt.Shell} in {app}" : prompt.Shell;
        DenyByDefault = prompt.DenyByDefault;
        Scrubbed = prompt.DirectoryWasAltered ? "Characters that cannot be shown were scrubbed from the folder." : string.Empty;
        Warning = DenyByDefault
            ? $"{prompt.App} can run agents in its terminal. Allow only if you opened this terminal yourself."
            : "Allow only a terminal you opened yourself.";
    }

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => true;

    /// <inheritdoc/>
    protected override string Asks => $"Load {Project} {Stage} into this terminal?";

    /// <inheritdoc/>
    internal override bool AnswersReturn => !DenyByDefault && base.AnswersReturn;

    internal string Project { get; }

    /// <summary>The project, and the vault its values come from when that is not the vault the request named.</summary>
    internal string ProjectLine { get; }

    /// <summary>The stage, such as dev.</summary>
    internal string Stage { get; }

    /// <summary>How many values the shell gets, in words: <c>3 values</c>.</summary>
    internal string Values { get; }

    internal IReadOnlyList<EnvApprovalKey> Keys { get; }

    internal bool HasNoKeys => Keys.Count == 0;

    /// <summary>The items the values come from, for Details.</summary>
    internal string Entries { get; }

    internal string FileLines { get; }

    internal string Directory { get; }

    /// <summary>The shell and the app it runs in, as keypaste read them: <c>zsh (pid 4242) in Terminal</c>.</summary>
    internal string Shell { get; }

    /// <summary>Whether Deny is the default, in an editor's terminal, where the allow is not the primary and takes no Return.</summary>
    internal bool DenyByDefault { get; }

    /// <summary>The key the allow shows after its label: Return where it answers Return, otherwise none.</summary>
    internal string AllowKey => DenyByDefault ? string.Empty : "\u21A9";

    internal string Scrubbed { get; }

    /// <summary>What allowing does, in one plain line.</summary>
    internal string Consequence => $"This terminal gets {Values} now, and again each time it enters the folder, until keypaste locks.";

    /// <summary>What the person checks before allowing, on its own line.</summary>
    internal string Warning { get; }
}
