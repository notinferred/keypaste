using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.Views.Settings;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>Share…, from an item's ⋯ menu: the form that makes one link, then that link until the sheet closes, over the screen it was opened from.</summary>
internal sealed partial class ShareDialogView : UserControl
{
    private SharingViewModel? _shown;

    public ShareDialogView() => AvaloniaXamlLoader.Load(this);

    // The keyboard goes into the dialog as it opens, so that Return and Escape reach it, to Copy link once the link is made, and to the passphrase once the person chose to type one.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_shown is not null)
        {
            _shown.PropertyChanged -= OnShownChanged;
        }

        _shown = DataContext as SharingViewModel;
        if (_shown is not null)
        {
            _shown.PropertyChanged += OnShownChanged;
            FocusFirst();
        }
    }

    private void OnShownChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SharingViewModel.IsMade) && _shown is { IsMade: true })
        {
            FocusFirst();
        }
        else if (e.PropertyName == nameof(SharingViewModel.TypesPassphrase) && _shown is { TypesPassphrase: true })
        {
            // The menu gives its own row the keyboard back as it closes, so this waits for it.
            Dispatcher.UIThread.Post(() => this.FindControl<MaskedInput>("TypedPassphrase")?.Focus(), DispatcherPriority.Input);
        }
    }

    private void FocusFirst() =>
        Dispatcher.UIThread.Post(
            () => new Control?[] { this.FindControl<Button>("CopySharedLink"), this.FindControl<Button>("CreateLink"), this.FindControl<Button>("RetryShare"), this.FindDescendantOfType<AccountSignInView>()?.FindControl<TextBox>("SignInEmail") }
                .FirstOrDefault(control => control is { IsEffectivelyVisible: true })?.Focus(),
            DispatcherPriority.Loaded);
}
