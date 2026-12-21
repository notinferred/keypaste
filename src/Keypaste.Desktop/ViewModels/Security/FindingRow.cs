using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// One finding as Security's list names it (210, A41): under its kind, its title and icon, and at its end the vault it is in while every
/// vault's are listed; its page is the row that acts on it.
/// </summary>
/// <param name="Owner">The vault's check that found it.</param>
/// <param name="Kind">The heading it is listed under, such as Reused or Weak.</param>
/// <param name="Title">What its row and its page's header say.</param>
/// <param name="Icon">The icon its row and its page's tile draw.</param>
/// <param name="Page">What its page shows and acts on.</param>
/// <param name="Key">What finds it again after a check, within its vault.</param>
internal sealed record FindingRow(RecommendationsViewModel Owner, string Kind, string Title, string Icon, object Page, string Key)
{
    /// <summary>A row headed by one item carries its icon. A group or other finding keeps its own symbol.</summary>
    internal FindingRow(RecommendationsViewModel owner, string kind, string title, FindingIcon item, object page, string key)
        : this(owner, kind, title, item.Kind, page, key) => StoredIcon = item.Stored;

    internal StoredIcon? StoredIcon { get; }

    /// <summary>Whether its title is a machine name, such as a key's, drawn in the monospace.</summary>
    internal bool IsMachineName { get; init; }

    /// <summary>Whether the person dismissed it; it is listed after those still to review.</summary>
    internal bool IsDismissed { get; init; }

    /// <summary>What its row says at its end: its vault while every vault's are listed, else nothing.</summary>
    internal string Sub => Owner.IsListedAcross ? Owner.VaultTitle : string.Empty;

    /// <summary>The line under its page's title: its kind, and its vault while every vault's are listed.</summary>
    internal string PageSub => Owner.IsListedAcross ? $"{Kind} · {Owner.VaultTitle}" : Kind;

    /// <summary>What dismisses it, or null for a finding that is acted on rather than dismissed.</summary>
    internal System.Windows.Input.ICommand? IgnoreCommand => Page switch
    {
        ReusedPassword reused => reused.IgnoreCommand,
        IRecommendationRow row => row.DismissCommand,
        VaultFinding { IsKeyFile: true } vault => vault.Owner.DismissFragileKeyFileCommand,
        VaultFinding vault => vault.Owner.DismissKeyDerivationCommand,
        _ => null,
    };

    /// <summary>What lists it to review again once dismissed, or null.</summary>
    internal System.Windows.Input.ICommand? ReviewAgainCommand => Page switch
    {
        ReusedPassword reused => reused.ReviewAgainCommand,
        IRecommendationRow row => row.ReviewAgainCommand,
        VaultFinding { IsKeyFile: true } vault => vault.Owner.ReviewFragileKeyFileAgainCommand,
        VaultFinding vault => vault.Owner.ReviewKeyDerivationAgainCommand,
        _ => null,
    };

    internal bool OffersIgnore => IgnoreCommand is not null && !IsDismissed;

    internal bool OffersReviewAgain => ReviewAgainCommand is not null && IsDismissed;

    /// <summary>Ignore's words: on a weak password it leaves the item out of every check, in the vault, so it says so.</summary>
    internal string IgnoreLabel => Page is PasswordRow { Finding.Problem: Keypaste.Core.Recommendations.PasswordProblem.Weak } weak ? weak.DismissLabel : Resources.Strings.Ignore;

    /// <summary>What a screen reader hears for Ignore, naming the finding.</summary>
    internal string IgnoreName => $"{IgnoreLabel}: {Title}";
}
