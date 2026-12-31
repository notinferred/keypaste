using System.Globalization;

namespace Keypaste.Model;

/// <summary>How many fields an agent may ask for together.</summary>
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
}
