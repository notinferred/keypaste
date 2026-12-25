namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>What every row of Recommendations can do, whatever it found.</summary>
internal interface IRecommendationRow : IOpensItem
{
    bool NeedsReview { get; }

    bool IsDismissed { get; }

    IRelayCommand DismissCommand { get; }

    RelayCommand ReviewAgainCommand { get; }
}
