using System.Globalization;
using Keypaste.Core.Recommendations;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>One weak, reused or expired password, as Security lists it: the item and the problem, never the value.</summary>
internal sealed class PasswordRow : IRecommendationRow
{
    private const int _namedSharers = 3;

    private readonly RecommendationsViewModel _owner;

    internal PasswordRow(RecommendationsViewModel owner, PasswordFinding finding, bool isDismissed)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(finding);

        Finding = finding;
        IsDismissed = isDismissed;
        Entry = owner.Named(finding.Entry);
        Mark = owner.MarkOf(finding.EntryUuid);

        _owner = owner;
        OpenCommand = new RelayCommand(() => owner.Open(this));
        ChangePasswordCommand = new RelayCommand(() => owner.ChangePassword(this));
        DismissCommand = new AsyncRelayCommand(() => owner.DismissAsync(this));
        ReviewAgainCommand = new RelayCommand(() => owner.ReviewAgain(this));
    }

    internal PasswordFinding Finding { get; }

    /// <summary>The item's title as a sentence names it.</summary>
    internal string Entry { get; }

    internal string Problem => Finding.Problem switch
    {
        PasswordProblem.Weak => "Weak password",
        PasswordProblem.Reused => "Reused password",
        _ => "Expired item",
    };

    internal string Where => Finding.Problem switch
    {
        PasswordProblem.Weak => $"on {Entry}, short or predictable enough to be guessed",
        PasswordProblem.Reused => $"on {Entry}, also on {Sharers()}",
        _ => string.Create(
            CultureInfo.InvariantCulture,
            $"on {Entry}, whose expiry date {(Finding.ExpiredUtc is { } expired ? PersonTime.Moment(expired.ToLocalTime()) : string.Empty)} has passed"),
    };

    /// <summary>The tile Items draws for the item.</summary>
    internal Controls.ItemMark Mark { get; }

    /// <summary>What picks the tile's hue, as Items picks it: the item's UUID.</summary>
    internal Guid Hue => Guid.TryParseExact(Finding.EntryUuid, "N", out var id) ? id : Guid.Empty;

    /// <summary>The row's muted second line: why the item is flagged.</summary>
    internal string Detail => Finding.Problem switch
    {
        PasswordProblem.Weak => "Short or predictable enough to be guessed",
        PasswordProblem.Reused => UseText.AlsoOn(Sharers()),
        _ => Finding.ExpiredUtc is { } expired ? UseText.Expired(expired) : string.Empty,
    };

    internal bool HasDetail => Detail.Length > 0;

    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string EntryPath => RecommendationsViewModel.Shown(Finding.Entry);

    /// <summary>A group's heading.</summary>
    internal static string Heading(PasswordProblem problem) => problem switch
    {
        PasswordProblem.Weak => "Weak passwords",
        PasswordProblem.Reused => "Reused passwords",
        _ => "Expired items",
    };

    /// <summary>What a group's heading means.</summary>
    internal static string Reason(PasswordProblem problem) => problem switch
    {
        PasswordProblem.Weak => "Short or predictable enough to be guessed.",
        PasswordProblem.Reused => "The same password is on more than one item.",
        _ => "Their expiry date has passed.",
    };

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

    internal bool OffersChangePassword => Finding.Problem == PasswordProblem.Weak && NeedsReview;

    /// <summary>Generate, on a weak or reused password still to review: the item in Items, in its edit with the generator open; an expired item's fix is its own.</summary>
    internal bool OffersGenerate => Finding.Problem != PasswordProblem.Expired && NeedsReview;

    /// <summary>Whether how to fix it applies: a password to change on its site and here, which an expired item's date doesn't say.</summary>
    internal bool SaysHowToFix => Finding.Problem != PasswordProblem.Expired;

    /// <summary>What a screen reader hears for Change password….</summary>
    internal string ChangePasswordName => $"Change the password of {Entry}";

    public AsyncRelayCommand DismissCommand { get; }

    IRelayCommand IRecommendationRow.DismissCommand => DismissCommand;

    public RelayCommand ReviewAgainCommand { get; }

    /// <summary>The other items holding the password: every one up to three, or two and how many more.</summary>
    private string Sharers()
    {
        List<string> names = [.. Finding.SharedWith.Select(_owner.Named).Order(StringComparer.Ordinal)];

        if (names.Count > _namedSharers)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{names[0]}, {names[1]} and {names.Count - 2} other items");
        }

        return names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
    }
}
