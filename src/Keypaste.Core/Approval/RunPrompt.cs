using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>One variable a run would inject, as a person is shown it: names, never a value.</summary>
/// <param name="Name">The variable name the command sees.</param>
/// <param name="Entry">Where its value lives, as <see cref="EntryName.Shown"/> writes it.</param>
/// <param name="Field">Which field of that entry.</param>
public sealed record RunPromptVariable(string Name, string Entry, string Field)
{
    /// <summary>What a run's prompt shows in place of an item for a value the person typed with Use once, which no item holds.</summary>
    public const string TypedForThisRun = "typed by you, for this run only";

    /// <summary>The field the variable's reference leads to, which decides it, such as <c>work/Stripe › Secret key</c>; null for a variable holding its own value.</summary>
    public string? Source { get; init; }

    /// <summary>When the item holding it expired, which the person is shown before it is used; null when it has not.</summary>
    public DateTimeOffset? Expired { get; init; }

    /// <summary>Whether the name changes how programs start, which the prompt warns about.</summary>
    public bool ChangesHowProgramsStart => RunRequestRules.ChangesHowProgramsStart(Name);
}

/// <summary>
/// What a person is shown before an agent's command is started with secrets in its environment:
/// who asks, the exact program and command line, where, which variables and why.
/// </summary>
/// <remarks>
/// <para>
/// The command and directory reach here only when <see cref="RunRequestRules"/> found nothing in them
/// a prompt would have to scrub, so what is shown is what runs. The program is the absolute path the
/// bridge resolved and will start, which is what an agent-written <c>./npm</c> cannot hide behind.
/// </para>
/// <para>
/// Like <see cref="ApprovalPrompt"/> it has nowhere to express a default button, a deadline or a
/// layout; the gate owns the deadline.
/// </para>
/// </remarks>
public sealed record RunPrompt
{
    /// <summary>The tool an agent called, as the prompt names it.</summary>
    public const string ToolName = "keypaste.run";

    /// <summary>What the requesting client calls itself, sanitized, or <c>an unnamed agent</c>.</summary>
    public required string Client { get; init; }

    /// <summary>The bridge's <c>--client-label</c>, sanitized, or null.</summary>
    public string? Label { get; init; }

    /// <summary>Who is asking, as the requester line says it: the name it gave and the app keypaste read it in.</summary>
    public RequesterIdentity Identity
    {
        get => _identity ?? new RequesterIdentity(Client, null);
        init => _identity = value;
    }

    private readonly RequesterIdentity? _identity;

    /// <summary>The agent's reason, sanitized and capped as a credential prompt's is.</summary>
    public required string Reason { get; init; }

    /// <summary>Whether the reason shown is shorter than the one the agent sent.</summary>
    public required bool ReasonWasTruncated { get; init; }

    /// <summary>Whether the reason had anything scrubbed out of it.</summary>
    public required bool ReasonWasAltered { get; init; }

    /// <summary>The absolute path of the program that starts.</summary>
    public required string Program { get; init; }

    /// <summary>The command as one line, exactly as the agent named it.</summary>
    public required string Command { get; init; }

    /// <summary>The directory it starts in, with every link resolved.</summary>
    public required string Directory { get; init; }

    /// <summary>The project, or <see cref="EnvReferenceResolution.MixedProject"/> for references.</summary>
    public required string Project { get; init; }

    /// <summary>The profile, or <see cref="EnvReferenceResolution.MixedProfile"/> for references across profiles.</summary>
    public required string Profile { get; init; }

    /// <summary>The variables, in the order the command receives them.</summary>
    public required IReadOnlyList<RunPromptVariable> Variables { get; init; }

    /// <summary>The environment's variables the command starts without, since agents may not use them, such as a private key.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];

    /// <summary>The ID of the item holding each of the vault's variables, which nobody is shown and which tells two items that look alike apart.</summary>
    internal IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>Where each variable's value lives, in <see cref="Variables"/> order.</summary>
    public IEnumerable<string> NamedEntries => Variables.Select(variable => variable.Entry);

    /// <summary>Each variable's name, in <see cref="Variables"/> order.</summary>
    public IEnumerable<string> VariableNames => Variables.Select(variable => variable.Name);

    /// <summary>Builds the prompt for a request <see cref="RunRequestRules"/> accepted.</summary>
    /// <param name="request">The request.</param>
    /// <param name="project">The project, or the mixed name for references.</param>
    /// <param name="profile">The profile, or the mixed name.</param>
    /// <param name="variables">The variables and where each comes from.</param>
    /// <returns>A prompt safe for any channel to render.</returns>
    public static RunPrompt For(
        RunRequest request,
        string project,
        string profile,
        IReadOnlyList<RunPromptVariable> variables)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(variables);

        var named = ApprovalPrompt.For(request.ClientName, new EntryName(string.Empty, project), "password", request.Reason, request.ClientLabel);

        return new RunPrompt
        {
            Client = named.Client,
            Label = named.Label,
            Identity = named.Identity,
            Reason = named.Reason,
            ReasonWasTruncated = named.ReasonWasTruncated,
            ReasonWasAltered = named.ReasonWasAltered,
            Program = request.Program,
            Command = EnvRequestRules.CommandLine(request.Command),
            Directory = request.Directory,
            Project = EntryNameSanitizer.Sanitize(project).Text,
            Profile = EntryNameSanitizer.Sanitize(profile).Text,
            Variables = variables,
        };
    }
}
