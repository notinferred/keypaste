using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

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
        Keys = [.. prompt.KeyEntries.Select(named => new EnvApprovalKey(named.Key, named.Entry))];
        Entries = string.Join(", ", prompt.NamedEntries);
        KeysShown = FirstAndMore(prompt.Keys);
        KeysTip = string.Join(", ", prompt.Keys);
        Meta = (prompt.Keys.Count == 1 ? "1 variable" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{prompt.Keys.Count} variables"))
            + (prompt.ReleasedFrom is { } vault ? $" from {vault}" : string.Empty) + " \u00b7 loads them into this shell only";
        FileLines = string.Join(Environment.NewLine, prompt.FileLines);
        Directory = prompt.Directory;
        Shell = prompt.App is { } app ? $"{prompt.Shell} in {app}" : prompt.Shell;
        _terminal = prompt.App ?? "Terminal";
        DenyByDefault = prompt.DenyByDefault;
        Scrubbed = prompt.DirectoryWasAltered ? "Characters that cannot be shown were scrubbed from the folder." : string.Empty;
        Warning = DenyByDefault ? $"{prompt.App} can run agents in its terminal. Allow only if you opened this terminal yourself." : string.Empty;
    }

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => true;

    /// <inheritdoc/>
    protected override string Asks => $"Load {Project} {Stage} into this terminal?";

    internal string Project { get; }

    /// <summary>The line under the headline: how many variables, from which vault when it isn't the one asked, and where they load.</summary>
    internal string Meta { get; }

    /// <summary>The stage, such as dev.</summary>
    internal string Stage { get; }

    /// <summary>The variables as their fact names them on one line: the first and how many more.</summary>
    internal string KeysShown { get; }

    /// <summary>Every variable's name, which pointing at the fact shows.</summary>
    internal string KeysTip { get; }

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

    internal string Scrubbed { get; }

    /// <summary>In an editor's terminal, where an agent can type, what the person checks before allowing; empty elsewhere.</summary>
    internal string Warning { get; }

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override string Wants => "wants to load variables into this shell";

    /// <summary>The head names the app the shell runs in, as keypaste read it from the system, or Terminal.</summary>
    internal override string Who => _terminal;

    private readonly string _terminal;

    /// <inheritdoc/>
    internal override string Headline => $"{Project} \u00b7 {Stage}";
}
