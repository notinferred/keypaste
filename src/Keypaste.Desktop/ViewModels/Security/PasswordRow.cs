using System.Globalization;
using Keypaste.Core.Recommendations;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>One weak, reused or expired password, as Security lists it: the item and the problem, never the value.</summary>
internal sealed class PasswordRow : IRecommendationRow
{
    private readonly SharerNames? _sharers;

    /// <param name="owner">The check that lists it.</param>
    /// <param name="finding">What was found.</param>
    /// <param name="isDismissed">Whether the person dismissed it.</param>
    /// <param name="sharers">The names of the items sharing a reused password, one for all of them; null for another problem.</param>
    internal PasswordRow(RecommendationsViewModel owner, PasswordFinding finding, bool isDismissed, SharerNames? sharers)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(finding);

        Finding = finding;
        IsDismissed = isDismissed;
        Entry = owner.Named(finding.Entry);
        Icon = owner.IconOf(finding.EntryUuid);

        _sharers = sharers;
        OpenCommand = new RelayCommand(() => owner.Open(this));
        ChangePasswordCommand = owner.Changes.Command(() => owner.ChangePassword(this));
        // A weak password's dismissal is written in the vault, any other's on this computer.
        DismissCommand = finding.Problem == PasswordProblem.Weak ? owner.Changes.Command(() => owner.DismissAsync(this)) : owner.Dismisses(() => owner.DismissAsync(this));
        ReviewAgainCommand = new RelayCommand(() => owner.ReviewAgain(this));
    }

    internal PasswordFinding Finding { get; }

    /// <summary>The item's title as a sentence names it.</summary>
    internal string Entry { get; }

    internal string Icon { get; }

    internal string Problem => Finding.Problem switch
    {
        PasswordProblem.Weak => "Weak password",
        PasswordProblem.Reused => "Reused password",
        _ => "Expired item",
    };

    internal string Where => Finding.Problem switch
    {
        PasswordProblem.Weak => $"on {Entry}, short or predictable enough to be guessed",
        PasswordProblem.Reused => $"on {Entry}, also on {_sharers?.Beside(Finding)}",
        _ => string.Create(
            CultureInfo.InvariantCulture,
            $"on {Entry}, whose expiry date {(Finding.ExpiredUtc is { } expired ? PersonTime.Moment(expired.ToLocalTime()) : string.Empty)} has passed"),
    };

    /// <summary>The row's muted second line: why the item is flagged.</summary>
    internal string Detail => Finding.Problem switch
    {
        PasswordProblem.Weak => "Short or predictable enough to be guessed",
        PasswordProblem.Reused => UseText.AlsoOn(_sharers?.Beside(Finding) ?? string.Empty),
        _ => Finding.ExpiredUtc is { } expired ? UseText.Expired(expired) : string.Empty,
    };

    internal bool HasDetail => Detail.Length > 0;

    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string EntryPath => RecommendationsViewModel.Shown(Finding.Entry);

    public bool IsDismissed { get; }

    public bool NeedsReview => !IsDismissed;

    internal string StateLabel => IsDismissed ? "Dismissed" : "Needs review";

    /// <summary>What Dismiss says before it is pressed: on a weak password it leaves the item out of every check, in the vault.</summary>
    internal string DismissLabel => Finding.Problem == PasswordProblem.Weak ? Resources.Strings.LeaveOutOfChecks : Resources.Strings.Dismiss;

    /// <summary>Why, for Leave out of checks; null for a plain Dismiss.</summary>
    internal string? DismissTip => Finding.Problem == PasswordProblem.Weak ? Resources.Strings.LeaveOutOfChecksTip : null;

    /// <summary>What a screen reader hears for the row.</summary>
    internal string Description => $"{Problem} {Where}, {StateLabel.ToLowerInvariant()}";

    /// <summary>Shows the item in Items, selected, where its password is replaced.</summary>
    public RelayCommand OpenCommand { get; }

    /// <summary>Change password…, on a weak password still to review: the item in Items, in its edit with the generator open.</summary>
    internal RelayCommand ChangePasswordCommand { get; }

    /// <summary>Generate, on a weak or reused password still to review: the item in Items, in its edit with the generator open; an expired item's fix is its own.</summary>
    internal bool OffersGenerate => Finding.Problem != PasswordProblem.Expired && NeedsReview;

    /// <summary>Whether how to fix it applies: a password to change on its site and here, which an expired item's date doesn't say.</summary>
    internal bool SaysHowToFix => Finding.Problem != PasswordProblem.Expired;

    /// <summary>What a screen reader hears for Change password….</summary>
    internal string ChangePasswordName => $"Change the password of {Entry}";

    public AsyncRelayCommand DismissCommand { get; }

    IRelayCommand IRecommendationRow.DismissCommand => DismissCommand;

    public RelayCommand ReviewAgainCommand { get; }
}
