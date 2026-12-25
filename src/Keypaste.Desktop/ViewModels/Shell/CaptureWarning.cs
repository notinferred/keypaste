using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>Closing the notice leaves the error in Settings until all remaining windows have accepted the request.</summary>
internal sealed partial class CaptureWarning : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Help))]
    internal partial string? Error { get; private set; }

    internal string Help => Error ?? Strings.CaptureToolsHelp;

    [ObservableProperty]
    internal partial string? Notice { get; private set; }

    internal void Report(bool? refused)
    {
        Error = refused switch
        {
            true => Strings.CaptureHideFailed,
            false => Strings.CaptureShowFailed,
            null => null,
        };
        Notice = Error;
    }

    [RelayCommand]
    private void Dismiss() => Notice = null;
}
