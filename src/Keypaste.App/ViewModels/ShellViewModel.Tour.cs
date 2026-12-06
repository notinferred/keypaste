using System.ComponentModel;
using Keypaste.App.Resources;

namespace Keypaste.App.ViewModels;

internal sealed partial class ShellViewModel
{
    private bool _tourWaits;

    /// <summary>The tour, as a dialog over the window: on its own once per computer after a vault is first created or opened here, then from Help › Take the tour.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTour))]
    internal partial TourViewModel? Tour { get; private set; }

    internal bool HasTour => Tour is not null;

    // A dialog the person or a link opened first, such as a received share, keeps the window until it closes.
    private bool HoldsADialog =>
        HasImport || HasShare || HasReceived || HasDiscardPrompt || HasHandedPrompt || HasFolderPrompt || HasSmartGroupEditor || IsWaitingForTouch;

    /// <summary>Shows the tour from its first card, unless it is showing already; while another dialog is up, once that dialog closes.</summary>
    internal void ShowTour()
    {
        if (_disposed || Tour is not null)
        {
            return;
        }

        if (HoldsADialog)
        {
            _tourWaits = true;
            return;
        }

        _tourWaits = false;
        Tour = new TourViewModel(EndTour);
    }

    private void ShowWaitingTour(object? sender, PropertyChangedEventArgs e)
    {
        if (_tourWaits && !HoldsADialog)
        {
            ShowTour();
        }
    }

    // The notice names the way back, since the tour never shows on its own again.
    private void EndTour(TourEnd end)
    {
        Tour = null;
        ShowToast(end == TourEnd.Done ? Strings.TourDone : Strings.TourSkipped, ToastTone.Information);
    }
}
