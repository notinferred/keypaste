namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>One password several logins share, as one finding (210): the logins, what fixes it, and Ignore for them all.</summary>
internal sealed class ReusedPassword
{
    internal ReusedPassword(RecommendationsViewModel owner, IReadOnlyList<PasswordRow> logins)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(logins);

        Logins = logins;
        IgnoreCommand = owner.Dismisses(async () =>
        {
            foreach (var login in Logins.Where(login => login.NeedsReview))
            {
                await login.DismissCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
        });
        ReviewAgainCommand = new RelayCommand(() =>
        {
            foreach (var login in Logins.Where(login => login.IsDismissed))
            {
                login.ReviewAgainCommand.Execute(null);
            }
        });
    }

    /// <summary>Each login that holds the password.</summary>
    internal IReadOnlyList<PasswordRow> Logins { get; }

    /// <summary>What its row says: how many logins use it.</summary>
    internal string Title => Resources.UseText.PasswordUsedBy(Logins.Count);

    /// <summary>Whether any login still needs review.</summary>
    internal bool NeedsReview => Logins.Any(login => login.NeedsReview);

    internal bool IsDismissed => !NeedsReview;

    /// <summary>Dismisses the finding on every login that shares the password.</summary>
    internal AsyncRelayCommand IgnoreCommand { get; }

    internal RelayCommand ReviewAgainCommand { get; }
}
