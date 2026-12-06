using Keypaste.App.Resources;

namespace Keypaste.App.ViewModels;

internal sealed partial class ShellViewModel
{
    /// <summary>The tour, as a dialog over the window: on its own once per computer after a vault is first created or opened here, then from Help › Take the tour.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTour))]
    internal partial TourViewModel? Tour { get; private set; }

    internal bool HasTour => Tour is not null;

    /// <summary>Shows the tour from its first card, unless it is showing already.</summary>
    internal void ShowTour()
    {
        if (_disposed || Tour is not null)
        {
            return;
        }

        Tour = new TourViewModel(EndTour);
    }

    // The notice names the way back, since the tour never shows on its own again.
    private void EndTour(TourEnd end)
    {
        Tour = null;
        ShowToast(end == TourEnd.Done ? Strings.TourDone : Strings.TourSkipped, ToastTone.Information);
    }
}
