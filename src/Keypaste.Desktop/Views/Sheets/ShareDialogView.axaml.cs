using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.Views.Settings;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>Share…, from an item's ⋯ menu: the form that makes one link, then that link until Done, over the screen it was opened from.</summary>
internal sealed partial class ShareDialogView : UserControl
{
    private SharingViewModel? _shown;

    public ShareDialogView() => AvaloniaXamlLoader.Load(this);

    // The keyboard goes into the dialog as it opens, so that Return and Escape reach it, and to Done once the link is made.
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
    }

    private void FocusFirst() =>
        Dispatcher.UIThread.Post(
            () => new Control?[] { this.FindControl<Button>("DoneShare"), this.FindControl<Button>("CreateLink"), this.FindControl<Button>("RetryShare"), this.FindDescendantOfType<AccountSignInView>()?.FindControl<TextBox>("SignInEmail") }
                .FirstOrDefault(control => control is { IsEffectivelyVisible: true })?.Focus(),
            DispatcherPriority.Loaded);
}
