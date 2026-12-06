namespace Keypaste.Core.Approval;

/// <summary>Who asks the person to type a value keypaste does not hold.</summary>
public enum ValueRequester
{
    /// <summary>An agent, through its bridge's <c>request_value</c>.</summary>
    Agent = 0,

    /// <summary><c>keypaste run</c>, whose command is shown in its box.</summary>
    Run = 1,

    /// <summary>The shell hook, loading a folder into a terminal.</summary>
    Hook = 2,
}

/// <summary>Whether a value prompt offers Use once, and why not when it does not.</summary>
public enum UseOnceOffer
{
    /// <summary>Offered: the value goes into one command and keypaste keeps nothing.</summary>
    Offered = 0,

    /// <summary>Not offered: the agent may not run commands, so there is no command for the value to go into.</summary>
    RunOff = 1,

    /// <summary>Not offered: the agent asked for an item's field, which no run of an agent names by itself.</summary>
    ForField = 2,
}

/// <summary>What the person chose to do with a value they typed.</summary>
public enum ValueAction
{
    /// <summary>Nothing: denied, or not answered.</summary>
    None = 0,

    /// <summary>Put into one command only; keypaste keeps nothing.</summary>
    UseOnce = 1,

    /// <summary>Saved as a field of an item, which then holds it until the person changes it.</summary>
    Save = 2,

    /// <summary>Not typed: an existing item that holds a field of the variable's name is put in the project's stage.</summary>
    Link = 3,

    /// <summary>Not typed: a value the vault holds under another name, which the prompt suggested, released as an approved read is.</summary>
    UseExisting = 4,
}

/// <summary>An item the person may save a typed value in, as Save as a field… lists it.</summary>
/// <param name="Path">The item's path, or empty for the stage's own keypaste item, made when it is not there yet.</param>
/// <param name="Title">The item's title, sanitized.</param>
/// <param name="Place">Where it is, its vault and groups, sanitized.</param>
/// <remarks>Never an item that already has a field of the name: a save is offered only for a name its stage or item does not hold.</remarks>
public sealed record ValueSaveTarget(string Path, string Title, string Place)
{
    /// <summary>Whether this is the stage's own item, which keypaste makes when the stage has none.</summary>
    public bool IsStageItem => Path.Length == 0;
}

/// <summary>An item outside the project's stage that holds a field of the variable's name, as Link to a project variable… lists it.</summary>
/// <param name="Path">The item's path.</param>
/// <param name="Title">The item's title, sanitized.</param>
/// <param name="Place">Where it is, sanitized.</param>
/// <param name="AlsoBrings">The item's other variables, which putting it in the stage brings along, sanitized.</param>
public sealed record ValueLinkTarget(string Path, string Title, string Place, IReadOnlyList<string> AlsoBrings);

/// <summary>
/// What a person is shown when an agent, a run or the shell hook needs a value keypaste does not hold: who asks, the project,
/// the stage and the variable first, the agent's words apart, and what each answer does. Never a value: only the person types one.
/// </summary>
/// <remarks>
/// It has no member for a value, a default button or a layout (THREATS.md T-2). An agent's request never pre-fills the input, and
/// what the person types never reaches the agent: Use once goes into one command, a save writes the vault (SECURITY.md law 2).
/// </remarks>
public sealed record ValuePrompt
{
    /// <summary>The longest command line a run's box shows, the same bound a run's own prompt has.</summary>
    public const int MaximumCommandLength = EnvReleasePrompt.MaximumCommandLength;

    /// <summary>Who asks.</summary>
    public required ValueRequester Requester { get; init; }

    /// <summary>Who the requester line names and the app it runs in.</summary>
    public required RequesterIdentity Identity { get; init; }

    /// <summary>The client's asserted name for an agent, sanitized; the runner's or hook's name otherwise.</summary>
    public required string Client { get; init; }

    /// <summary>The bridge's label, sanitized, or null.</summary>
    public string? Label { get; init; }

    /// <summary>The project, sanitized; empty for an item's field.</summary>
    public string Project { get; init; } = string.Empty;

    /// <summary>The stage, sanitized; empty for an item's field.</summary>
    public string Stage { get; init; } = string.Empty;

    /// <summary>The variable, or the field an agent named, sanitized.</summary>
    public required string Variable { get; init; }

    /// <summary>For an item's field, the item's path, sanitized; empty for a project's variable.</summary>
    public string Item { get; init; } = string.Empty;

    /// <summary>Whether the stage is protected, which the prompt says, and why no other stage's value is offered for it.</summary>
    public bool Protected { get; init; }

    /// <summary>The agent's reason, sanitized and capped, untrusted; empty for a run or the hook.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Whether the reason was cut short.</summary>
    public bool ReasonWasTruncated { get; init; }

    /// <summary>Whether anything the requester sent had to be scrubbed.</summary>
    public bool WasAltered { get; init; }

    /// <summary>A run's command line, sanitized, which its box shows; empty for an agent or the hook.</summary>
    public string Command { get; init; } = string.Empty;

    /// <summary>The folder a run starts in or the hook loads, sanitized; empty for an agent.</summary>
    public string Directory { get; init; } = string.Empty;

    /// <summary>Whether Use once is offered, and why not.</summary>
    public UseOnceOffer UseOnce { get; init; }

    /// <summary>Where Save as a field… may save it; empty offers no save.</summary>
    public IReadOnlyList<ValueSaveTarget> SaveTargets { get; init; } = [];

    /// <summary>The items Link to a project variable… lists; empty offers no link.</summary>
    public IReadOnlyList<ValueLinkTarget> LinkTargets { get; init; } = [];

    /// <summary>The values the vault holds under other names that the request likely means, for Use this (<see cref="ExistingValues"/>).</summary>
    public IReadOnlyList<ValueSuggestion> Suggestions { get; init; } = [];

    /// <summary>Whether it asks for an item's field rather than a project's variable.</summary>
    public bool ForField => Item.Length > 0;

    /// <summary>A prompt for an agent's request for a project's variable or an item's field, sanitizing everything untrusted on the way in.</summary>
    /// <param name="client">The client's asserted name, or null.</param>
    /// <param name="label">The bridge's label, or null.</param>
    /// <param name="project">The project, or empty for an item's field.</param>
    /// <param name="stage">The stage, or empty for an item's field.</param>
    /// <param name="variable">The variable or field.</param>
    /// <param name="item">The item's path for a field, or empty.</param>
    /// <param name="reason">The agent's words, verbatim.</param>
    /// <returns>The prompt, with nothing offered yet.</returns>
    public static ValuePrompt ForAgent(string? client, string? label, string project, string stage, string variable, string item, string reason)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(reason);

        var asked = ApprovalPrompt.For(client, EntryName.Parse(item.Length > 0 ? item : project.Length > 0 ? project : "value"), variable, reason, label);
        var shownProject = EntryNameSanitizer.Sanitize(project);
        var shownStage = EntryNameSanitizer.Sanitize(stage);
        var shownVariable = EntryNameSanitizer.Sanitize(variable, CredentialFields.MaximumFieldLength);

        return new ValuePrompt
        {
            Requester = ValueRequester.Agent,
            Identity = asked.Identity,
            Client = asked.Client,
            Label = asked.Label,
            Project = shownProject.Text,
            Stage = shownStage.Text,
            Variable = shownVariable.Text,
            Item = item.Length > 0 ? asked.Entry : string.Empty,
            Protected = stage.Length > 0 && EnvProfileNames.IsProtected(stage),
            Reason = asked.Reason,
            ReasonWasTruncated = asked.ReasonWasTruncated,
            WasAltered = asked.ReasonWasAltered || (item.Length > 0 && asked.EntryWasAltered) || shownProject.WasAltered || shownStage.WasAltered || shownVariable.WasAltered,
        };
    }

    /// <summary>A prompt for a run's or the shell hook's missing variable.</summary>
    /// <param name="requester"><see cref="ValueRequester.Run"/> or <see cref="ValueRequester.Hook"/>.</param>
    /// <param name="identity">Who the requester line names.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="command">A run's command, or empty for the hook.</param>
    /// <param name="directory">The folder it runs in or loads.</param>
    /// <returns>The prompt, with nothing offered yet.</returns>
    public static ValuePrompt ForTerminal(ValueRequester requester, RequesterIdentity identity, string project, string stage, string variable, string command, string directory)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(directory);

        var shownCommand = DisplayTextSanitizer.Sanitize(command, MaximumCommandLength);

        return new ValuePrompt
        {
            Requester = requester,
            Identity = identity,
            Client = identity.Agent,
            Project = EntryNameSanitizer.Sanitize(project).Text,
            Stage = EntryNameSanitizer.Sanitize(stage).Text,
            Variable = EntryNameSanitizer.Sanitize(variable, CredentialFields.MaximumFieldLength).Text,
            Protected = EnvProfileNames.IsProtected(stage),
            Command = shownCommand.Text,
            Directory = DisplayTextSanitizer.Sanitize(directory, EnvReleasePrompt.MaximumDirectoryLength).Text,
            WasAltered = shownCommand.WasAltered,
        };
    }
}

/// <summary>The person's answer to a value prompt: what to do, the value they typed for Use once or a save, and the item they chose.</summary>
/// <param name="Answer">What they said, or why they were not asked; only an allow with an action does anything.</param>
/// <param name="Action">What they chose.</param>
/// <param name="Value">The value they typed or pasted, for Use once and a save; null for a link, a suggestion or a denial.</param>
/// <param name="Target">The index of the save or link target, or of the suggestion, they chose, or null.</param>
public readonly record struct ValueAnswer(ApprovalAnswer Answer, ValueAction Action, string? Value, int? Target)
{
    /// <summary>With <see cref="ValueAction.UseExisting"/>, whether the stage also keeps a copy of the value as its variable.</summary>
    public bool KeepsCopy { get; init; }

    /// <summary>A value prompt nobody could be shown.</summary>
    public static ValueAnswer NoChannel { get; } = new(ApprovalAnswer.NoChannel, ValueAction.None, null, null);

    /// <summary>A refusal of any kind, carrying nothing.</summary>
    /// <param name="answer">Why.</param>
    /// <returns>The answer.</returns>
    public static ValueAnswer Refused(ApprovalAnswer answer) => new(answer, ValueAction.None, null, null);

    /// <summary>Names the answer and the action, never the value.</summary>
    /// <returns>The answer and the action.</returns>
    public override string ToString() => $"{Answer} {Action}";
}
