using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Sheets;

namespace Keypaste.Desktop.Views.Sheets;

internal sealed partial class KdbxImportView : UserControl
{
    private readonly MaskedInput _password;
    private KdbxImportViewModel? _watched;
    private TopLevel? _root;

    public KdbxImportView()
    {
        AvaloniaXamlLoader.Load(this);

        _password = this.FindControl<MaskedInput>("ImportPassword")!;
        _password.Submitted += (_, _) => Model?.UnlockCommand.Press();

        // The view is built with the shell and hidden; a dialog opens when it is given a model.
        DataContextChanged += (_, _) =>
        {
            if (_watched is not null)
            {
                _watched.PropertyChanged -= OnModelChanged;
            }

            _watched = Model;

            if (_watched is not null)
            {
                _watched.PropertyChanged += OnModelChanged;
                FocusLater(_watched.ShowsUnlockForm ? _password : First("ChooseCopy", "ChooseAnother", "ImportConfirm"));
            }
        };
    }

    private KdbxImportViewModel? Model => DataContext as KdbxImportViewModel;

    // Esc and Enter are taken at the window, so they work wherever focus sits while the dialog is open.
    // Esc is taken on the way down, before the password field clears itself with it; Enter on the way
    // up, after the password field has submitted the unlock.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _root = TopLevel.GetTopLevel(this);
        _root?.AddHandler(KeyDownEvent, OnRootEscape, RoutingStrategies.Tunnel);
        _root?.AddHandler(KeyDownEvent, OnRootKeyDown);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _root?.RemoveHandler(KeyDownEvent, OnRootEscape);
        _root?.RemoveHandler(KeyDownEvent, OnRootKeyDown);
        _root = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRootEscape(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled || Model is not { } model)
        {
            return;
        }

        model.CancelCommand.Press();
        e.Handled = true;
    }

    private void OnRootKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || Model is not { } model)
        {
            return;
        }

        if (e.Key == Key.Enter && model.ShowsConfirm && model.ConfirmCommand.CanExecute(null))
        {
            model.ConfirmCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>A choice to copy takes the keyboard to the password; once the password field goes, it moves to the confirm button rather than out of the dialog.</summary>
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(KdbxImportViewModel.ShowsUnlockForm) && Model is { ShowsUnlockForm: true })
        {
            FocusLater(_password);
            return;
        }

        if (e.PropertyName is not (nameof(KdbxImportViewModel.NeedsUnlock) or nameof(KdbxImportViewModel.ShowsChoice)) || Model is not { NeedsUnlock: false, ShowsChoice: false })
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
                var stays = focused is { IsEffectivelyVisible: true } && focused != _password && this.IsVisualAncestorOf(focused);

                if (!stays)
                {
                    First("ImportConfirm")?.Focus();
                }
            },
            DispatcherPriority.Background);
    }

    private Button? First(params string[] names) =>
        names.Select(name => this.FindControl<Button>(name)).FirstOrDefault(button => button is { IsVisible: true });

    private static void FocusLater(Control? control)
    {
        if (control is not null)
        {
            Dispatcher.UIThread.Post(() => control.Focus(), DispatcherPriority.Background);
        }
    }
}
