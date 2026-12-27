using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The signs drawn before an answer's word: one for its answer, or two where the answers inside a row differ.</summary>
/// <param name="IsFree">Whether something goes without asking.</param>
/// <param name="IsAsk">Whether something asks.</param>
/// <param name="IsNo">Whether something is never allowed.</param>
internal sealed record AnswerSigns(bool IsFree, bool IsAsk, bool IsNo)
{
    /// <summary>No sign, for a row that says something else.</summary>
    internal static AnswerSigns None { get; } = new(false, false, false);

    /// <summary>The signs of these answers.</summary>
    internal static AnswerSigns Of(IEnumerable<AccessRule> answers)
    {
        var all = answers.ToHashSet();
        return new AnswerSigns(all.Contains(AccessRule.Allow), all.Contains(AccessRule.Ask), all.Contains(AccessRule.Block));
    }

    /// <summary>Whether there is one to draw.</summary>
    internal bool IsShown => IsFree || IsAsk || IsNo;
}
