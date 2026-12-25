
namespace Keypaste.Core.Requests;

/// <summary>The shape of an agent's request to save a value, checked by the bridge before it asks and by the owner again.</summary>
public static class SaveRequestRules
{
    /// <summary>The field that names an item's password.</summary>
    public const string Password = "password";

    /// <summary>The longest value an agent may supply, room for a PEM key or a long token.</summary>
    public const int MaximumSuppliedLength = 16384;

    /// <summary>Why an agent can't have an item created under a title that would be filled in from another field or item.</summary>
    internal const string TitleStandsForAnother = "a new item's title is the title itself, with no reference and no KeePass placeholder in it, such as {PASSWORD}";

    /// <summary>Why a text holding a character the vault's format can't keep isn't taken, completing a sentence that names it.</summary>
    internal const string Unstorable = "holds a character keypaste can't store";

    /// <summary>Why an agent can't have an item created under a title, or null.</summary>
    /// <param name="title">The new item's title.</param>
    internal static string? TitleRefusal(string title) =>
        !Internal.KeePassInterop.CanHold(title) ? $"the new item's title {Unstorable}"
        : KeePassPlaceholders.StandsForAnotherValue(title) ? TitleStandsForAnother : null;

    /// <summary>Why a request names no place a value can be saved, or null.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The argument and the rule it breaks, or null.</returns>
    public static CredentialRequestProblem? Check(SaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Value is { } value && (value.Length is 0 or > MaximumSuppliedLength || value.Contains('\0', StringComparison.Ordinal)))
        {
            return new CredentialRequestProblem("value", $"is the value to save, 1 to {MaximumSuppliedLength} characters with no NUL");
        }

        if (request.Value is { } given && !Internal.KeePassInterop.CanHold(given))
        {
            return new CredentialRequestProblem("value", Unstorable);
        }

        if (request.Value is { } text && KeePassPlaceholders.StandsForAnotherValue(text))
        {
            return new CredentialRequestProblem("value", "is the value itself, with no reference and no KeePass placeholder in it, such as {PASSWORD}; the person can link or type one in keypaste");
        }

        var item = request.Item.Length > 0 || request.Field.Length > 0;
        var project = request.Project.Length > 0 || request.Environment.Length > 0 || request.Key.Length > 0;

        if (item == project)
        {
            return new CredentialRequestProblem("item", "names an item and a field, or a project, a stage and a key, and not both");
        }

        if (project)
        {
            return request.Project.Length == 0 || request.Environment.Length == 0 || request.Key.Length == 0
                ? new CredentialRequestProblem("project", "goes with a stage and a key")
                : CredentialRequestRules.Check("project", "password", request.Reason) is { } reason ? reason : null;
        }

        if (CredentialRequestRules.Check(request.Item, Password, request.Reason) is { } problem)
        {
            return problem;
        }

        if (EntryHandle.Classify(request.Item) != EntryAddressKind.Path)
        {
            return new CredentialRequestProblem("item", "is the item's path, such as work/github");
        }

        return string.Equals(request.Field, Password, StringComparison.Ordinal)
            || (CredentialFields.IsAgentCustom(request.Field) && !CredentialFields.IsPasskey(request.Field))
                ? null
                : new CredentialRequestProblem("field", "is password or a custom field's name");
    }
}
