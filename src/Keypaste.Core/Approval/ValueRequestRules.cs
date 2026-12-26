using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// The shape of a request for a value by what it is for, and how its line says where a value came from. One place, so the bridge, the owner
/// and every front end decide alike.
/// </summary>
/// <remarks>
/// A held value is a request for a stored value and follows its own approval. A value nothing holds is typed by the person on keypaste's
/// card, asked every time, and never reaches the agent (SECURITY.md law 2). A stage that lacks a variable another stage of its project holds
/// is offered that value, never assumed, and a protected stage is never offered another stage's value (THREATS.md T-78).
/// </remarks>
public static class ValueRequestRules
{
    /// <summary>Where a typed value came from, as its audit line records it.</summary>
    public const string TypedByThePerson = "typed by the person";

    /// <summary>Where a value copied from another stage came from, as its audit line records it.</summary>
    public const string FromAnotherStage = "another stage's value, chosen by the person";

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
            || (CredentialFields.IsAgentCustom(request.Field) && !CredentialFields.IsPasskey(request.Field))
                ? null
                : new CredentialRequestProblem("field", "is password or a custom field's name");
    }
}
