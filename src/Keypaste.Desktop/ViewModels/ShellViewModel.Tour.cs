using System.ComponentModel;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

internal sealed partial class ShellViewModel
{
    // How often a waiting tour looks again, since a sheet closing or an agent's prompt ending raises nothing the shell hears.
    private static readonly TimeSpan _tourLooksAgain = TimeSpan.FromSeconds(1);

    private bool _tourWaits;
    private Action? _tourShown;
    private ITimer? _tourWait;

    /// <summary>The tour, as a dialog over the window: on its own once per computer after a vault is first created or opened here, then from Help › Take the tour.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTour))]
    internal partial TourViewModel? Tour { get; private set; }

    internal bool HasTour => Tour is not null;

    // What the menus wait behind, and an agent's prompt: whatever the person or an agent put up first keeps the window until it ends.
    private bool HoldsADialog =>
        HasImport || HasShare || HasReceived || HasDiscardPrompt || HasHandedPrompt || HasFolderPrompt || HasSmartGroupEditor
        || HasGeneratorPopover || HasGeneratorHistory || HasSheet || IsWaitingForTouch
        || (Vaults?.IsAsking ?? Authority?.IsAsking) == true;

    /// <summary>
    /// Shows the tour from its first card, unless it is showing already; while another dialog, a sheet or an agent's prompt is up,
    /// once that ends.
    /// </summary>
    /// <param name="shown">Called once, when the tour actually shows.</param>
    internal void ShowTour(Action? shown = null)
    {
        if (_disposed || Tour is not null)
        {
            return;
        }

        _tourShown ??= shown;

        if (HoldsADialog)
        {
            WaitForTour();
            return;
        }

        StopWaitingForTour();
        Tour = new TourViewModel(EndTour);
        var then = _tourShown;
        _tourShown = null;
        then?.Invoke();
    }

    private void WaitForTour()
    {
        _tourWaits = true;
        _tourWait ??= _clock.CreateTimer(_ => Post(ShowWaitingTour), null, _tourLooksAgain, _tourLooksAgain);
    }

    private void StopWaitingForTour()
    {
        _tourWaits = false;
        _tourWait?.Dispose();
        _tourWait = null;
    }

    private void ShowWaitingTour(object? sender, PropertyChangedEventArgs e) => ShowWaitingTour();

    private void ShowWaitingTour()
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
