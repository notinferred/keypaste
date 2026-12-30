using System.Globalization;

namespace Keypaste.Messages.Requests;

/// <summary>What a linked set's arguments must satisfy before anything is decided, applied by the bridge and again by the owner.</summary>
public static class SetRequestRules
{
    /// <summary>The fewest fields a set names; one field is <c>request_credential</c>'s.</summary>
    public const int MinimumFields = 2;

    /// <summary>The most fields an agent may ask for at once until the person says otherwise.</summary>
    public const int DefaultFields = 4;

    /// <summary>The most the person can let one prompt release (docs/security-model.md law 2): what its card shows without scrolling on a small screen where each name fits a line. Longer names wrap, and the card says how many are asked for.</summary>
    public const int MaximumFields = 6;

    /// <summary>What an agent is told that asked for more values than the person lets it.</summary>
    /// <param name="asked">How many it asked for.</param>
    /// <param name="most">How many it may ask for.</param>
    /// <returns>The reason.</returns>
    public static string TooMany(int asked, int most) => most < MinimumFields
        ? "this agent may ask for one value at a time; ask for each by itself"
        : string.Create(CultureInfo.InvariantCulture, $"this agent may ask for at most {most} values at once, and this request names {asked}; ask for fewer");

    /// <summary>Finds the first argument a set breaks the rules with.</summary>
    /// <param name="items">The fields asked for, the anchor's first.</param>
    /// <param name="reason">The agent's reason.</param>
    /// <returns>The argument and its rule, or null when the set is well formed.</returns>
    public static CredentialRequestProblem? Check(IReadOnlyList<SetItem> items, string reason)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(reason);

        if (items.Count is < MinimumFields or > MaximumFields)
        {
            return new("items", string.Create(CultureInfo.InvariantCulture, $"must name {MinimumFields} to {MaximumFields} fields"));
        }

        foreach (var item in items)
        {
            if (string.Equals(item.Field, CredentialFields.Attachment, StringComparison.Ordinal))
            {
                return new("field", "must not be an attachment; ask for one by itself");
            }

            if (CredentialRequestRules.Check(item.Entry, item.Field, null, reason) is { } problem)
            {
                return problem;
            }
        }

        if (items.Distinct().Count() != items.Count)
        {
            return new("items", "must name each field once");
        }

        return null;
    }
}
