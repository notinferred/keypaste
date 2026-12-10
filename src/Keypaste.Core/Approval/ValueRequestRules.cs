using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>Whether a variable or field asked for is held in its stage, held only in another stage of its project, or held nowhere.</summary>
public enum ValueHolding
{
    /// <summary>The stage, or the item, holds it: the request is a request for a stored value.</summary>
    Held = 0,

    /// <summary>The stage lacks it and another stage of the project holds it.</summary>
    HeldInOtherStage = 1,

    /// <summary>Nothing holds it.</summary>
    Missing = 2,
}

/// <summary>What keypaste does with a request for a value.</summary>
public enum ValueStep
{
    /// <summary>A held value: asked and released as a request for that field is (Deny, Allow once, Always allow by the rules).</summary>
    Release = 0,

    /// <summary>Refused without a prompt.</summary>
    Refuse = 1,

    /// <summary>The other stage's value is offered first; Enter another value opens the value prompt.</summary>
    OfferReuse = 2,

    /// <summary>The value prompt: the person types it, or denies.</summary>
    AskValue = 3,
}

/// <summary>What a request for a value comes to before anybody is asked.</summary>
/// <param name="Step">What happens.</param>
/// <param name="UseOnce">Whether a value prompt offers Use once.</param>
/// <param name="Method">How a refusal is recorded; <see cref="AuditMethod.Prompt"/> otherwise.</param>
/// <param name="Refusal">keypaste's words for a refusal, or null.</param>
public sealed record ValuePlan(ValueStep Step, UseOnceOffer UseOnce, AuditMethod Method, string? Refusal);

/// <summary>
/// The rules for a value an agent, a run or the shell hook asks for: the request's shape, and what keypaste does before anybody is
/// asked. One place, so the bridge, the owner and every front end decide alike.
/// </summary>
/// <remarks>
/// <para>
/// A held value is a request for a stored value and follows its own approval. A value nothing holds is typed by the person in
/// keypaste's prompt and never reaches the agent (SECURITY.md law 2): Use once goes into one command, a save or a link writes the
/// vault, asked every time and never under a read's Always allow. A stage that lacks a variable another stage of its project holds
/// is offered that value first, never assumed, and a protected stage is never offered another stage's value (THREATS.md T-78).
/// </para>
/// <para>
/// The category Block refuses without a prompt, as it refuses a read. A name the person denied in this unlock is refused without a
/// prompt, for the same requester, until the vault locks, and the refusal is recorded (THREATS.md T-77).
/// </para>
/// </remarks>
public static class ValueRequestRules
{
    /// <summary>How long a value typed with Use once waits for the agent's run: long enough to start it, short enough not to linger.</summary>
    public static readonly TimeSpan OneUseWindow = TimeSpan.FromMinutes(2);

    /// <summary>Where a typed value came from, as its audit line records it.</summary>
    public const string TypedByThePerson = "typed by the person";

    /// <summary>Where a value the person chose among a prompt's suggestions came from, as its audit line records it.</summary>
    public const string HeldUnderAnotherName = "a value the vault holds under another name, chosen by the person";

    /// <summary>Where a value copied from another stage came from, as its audit line records it.</summary>
    public const string FromAnotherStage = "another stage's value, chosen by the person";

    /// <summary>Why a request for a name denied earlier is refused, without the time.</summary>
    public const string DeniedUntilLock = "keypaste won't ask again until the vault locks";

    /// <summary>Why the shape of a request is wrong, or null.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The argument and the rule it breaks, or null.</returns>
    public static CredentialRequestProblem? Check(ValueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var item = request.Item.Length > 0 || request.Field.Length > 0;
        var project = request.Project.Length > 0 || request.Stage.Length > 0 || request.Variable.Length > 0 || request.VariableId.Length > 0;

        if (item == project)
        {
            return new CredentialRequestProblem("project", "names a project, a stage and a variable, or an item and a field, and not both");
        }

        if (project)
        {
            if (request.Project.Length == 0 || request.Stage.Length == 0 || request.Variable.Length == 0)
            {
                return new CredentialRequestProblem("project", "goes with a stage and a variable");
            }

            if (!EnvConvention.IsValidProject(request.Project, out _))
            {
                return new CredentialRequestProblem("project", "is a project's name");
            }

            if (!EnvProfileNames.IsValid(request.Stage, out _))
            {
                return new CredentialRequestProblem("stage", "is a stage's name, such as dev");
            }

            if (!EnvConvention.IsValidKey(request.Variable, out _))
            {
                return new CredentialRequestProblem("variable", "is a variable's name, letters, digits and _ not starting with a digit");
            }

            if (request.VariableId.Length > 0 && !Projects.ProjectIds.IsValid(request.VariableId))
            {
                return new CredentialRequestProblem("id", "is the variable's ID from its kp:// reference");
            }

            return CredentialRequestRules.Check("project", SaveRequestRules.Password, request.Reason);
        }

        if (CredentialRequestRules.Check(request.Item, SaveRequestRules.Password, request.Reason) is { } problem)
        {
            return problem;
        }

        if (EntryHandle.Classify(request.Item) != EntryAddressKind.Path)
        {
            return new CredentialRequestProblem("item", "is the item's path, such as work/github");
        }

        return string.Equals(request.Field, SaveRequestRules.Password, StringComparison.Ordinal)
            || (CredentialFields.IsAgentCustom(request.Field) && !FieldCategories.IsPasskey(request.Field))
                ? null
                : new CredentialRequestProblem("field", "is password or a custom field's name");
    }

    /// <summary>What happens to a request before anybody is asked.</summary>
    /// <param name="requester">Who asks.</param>
    /// <param name="forField">Whether it names an item's field rather than a project's variable.</param>
    /// <param name="stage">The stage asked for; empty for a field.</param>
    /// <param name="holding">What holds the value.</param>
    /// <param name="rule">The rule for the value's category for this requester: a project variable's, or a custom field's.</param>
    /// <param name="runs">Whether this agent may run commands, which Use once needs; true for a run or the hook.</param>
    /// <param name="deniedAt">When the person denied this name for this requester in this unlock, or null.</param>
    /// <returns>The plan.</returns>
    public static ValuePlan Plan(ValueRequester requester, bool forField, string stage, ValueHolding holding, CategoryRule rule, bool runs, DateTimeOffset? deniedAt)
    {
        ArgumentNullException.ThrowIfNull(stage);

        if (rule == CategoryRule.Block)
        {
            return new ValuePlan(ValueStep.Refuse, UseOnceOffer.Offered, AuditMethod.Blocked, $"{(forField ? "custom fields" : "project variables")} are blocked for this agent");
        }

        if (deniedAt is { } at)
        {
            return new ValuePlan(ValueStep.Refuse, UseOnceOffer.Offered, AuditMethod.NameDenied, DeniedEarlier(at));
        }

        if (holding == ValueHolding.Held)
        {
            return new ValuePlan(ValueStep.Release, UseOnceOffer.Offered, AuditMethod.Prompt, null);
        }

        var useOnce = forField ? UseOnceOffer.ForField
            : requester == ValueRequester.Agent && !runs ? UseOnceOffer.RunOff
            : UseOnceOffer.Offered;

        // Offered, never assumed, and never for a protected stage, whose value must be its own.
        return holding == ValueHolding.HeldInOtherStage && !forField && !EnvProfileNames.IsProtected(stage)
            ? new ValuePlan(ValueStep.OfferReuse, useOnce, AuditMethod.Prompt, null)
            : new ValuePlan(ValueStep.AskValue, useOnce, AuditMethod.Prompt, null);
    }

    /// <summary>Who asked and for what, as a denial is held under until the vault locks.</summary>
    /// <param name="requester">The requester's key: an agent's label, or a terminal's.</param>
    /// <param name="where">The project and stage, or the item.</param>
    /// <param name="variable">The variable or field.</param>
    /// <returns>The key.</returns>
    public static string DeniedKey(string requester, string where, string variable)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(variable);

        return string.Join('\0', "value", requester, where, variable);
    }

    /// <summary>Why a name denied earlier is refused, naming when, as the refusal the agent receives and Activity says it.</summary>
    /// <param name="at">When the person denied it.</param>
    /// <returns>The words.</returns>
    public static string DeniedEarlier(DateTimeOffset at) =>
        $"the person denied it at {at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)}, and {DeniedUntilLock}";
}
