using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What Security's last check says about one item's password, as the item's pane shows it: its problems, or none when it rated strong.</summary>
/// <param name="Problems">The weak, reused and expired findings on the item that nobody dismissed.</param>
internal sealed record ItemSecurity(IReadOnlyList<PasswordRow> Problems)
{
    internal bool IsStrong => Problems.Count == 0;

    /// <summary>The card's heading: Strong password, or the first problem.</summary>
    internal string Title => IsStrong ? Resources.Strings.StrongPassword : Problems[0].Problem;

    /// <summary>Why, in a sentence for each problem, never a value.</summary>
    internal string Explanation => IsStrong
        ? Resources.Strings.StrongPasswordExplanation
        : string.Join(" ", Problems.Where(problem => problem.HasDetail).Select(problem => $"{problem.Detail}."));
}
