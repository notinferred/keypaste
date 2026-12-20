using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.ViewModels.Sheets;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>A share link opened in keypaste, over the screen it arrived on.</summary>
internal sealed partial class ReceiveShareView : UserControl
{
    private ReceiveShareViewModel? _shown;

    public ReceiveShareView() => AvaloniaXamlLoader.Load(this);

    // The keyboard goes into the sheet as it opens, so that Return and Escape reach it.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_shown is not null)
        {
            _shown.PropertyChanged -= OnShownChanged;
        }

        _shown = DataContext as ReceiveShareViewModel;
        if (_shown is not null)
        {
            _shown.PropertyChanged += OnShownChanged;
            // The link may already need a passphrase by the time the sheet is built.
            FocusFirst("ReceiveLink", "ReceivePassphrase", "OpenReceived", "CloseReceive");
        }
    }

    // Open takes the keyboard once the sheet has said how often the link opens; a question to leave gives it to Cancel, and back.
    private void OnShownChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReceiveShareViewModel.IsReady) when _shown is { IsReady: true }:
                FocusFirst("ReceivePassphrase", "OpenReceived");
                break;

            case nameof(ReceiveShareViewModel.IsAskingToLeave):
                FocusFirst(_shown is { IsAskingToLeave: true } ? ["KeepReceived"] : ["AddReceivedToVault", "CloseReceived"]);
                break;
        }
    }

    private void FocusFirst(params string[] names) =>
        Dispatcher.UIThread.Post(
            () => names.Select(name => this.FindControl<Control>(name))
                .FirstOrDefault(control => control is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })?.Focus(),
            DispatcherPriority.Loaded);
}
