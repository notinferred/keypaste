using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Core.Terms;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class UnlockView : UserControl
{
    private readonly FileDragData.Judged<bool> _judged = new();
    private readonly UnlockForm _form;
    private UnlockViewModel? _watched;
    private TermsWindow? _terms;

    public UnlockView()
    {
        AvaloniaXamlLoader.Load(this);
        Cue = this.FindControl<DropCue>(nameof(Cue))!;
        _form = this.FindControl<UnlockForm>("Form")!;

        var another = this.FindControl<Button>("OpenAnotherVault")!;
        ((MenuFlyout)another.Flyout!).Opening += (menu, _) => ListOtherVaults((MenuFlyout)menu!);

        var terms = this.FindControl<Button>("ReadTerms")!;
        terms.Click += (_, _) => OpenTerms(terms);

        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);

        DataContextChanged += (_, _) =>
        {
            if (_watched is not null)
            {
                _watched.FileChosen -= OnFileChosen;
            }

            _watched = Model;

            if (_watched is not null)
            {
                _watched.FileChosen += OnFileChosen;
            }
        };
    }

    // The vaults this computer opened, but the one on screen, each choosing it; then a file, and a new vault. Built as the menu opens, so it lists them as they are.
    private void ListOtherVaults(MenuFlyout menu)
    {
        menu.Items.Clear();

        if (Model is not { } model)
        {
            return;
        }

        foreach (var vault in model.OtherVaults)
        {
            menu.Items.Add(new MenuItem
            {
                Header = vault.Exists ? vault.Title : $"{vault.Title} ({Keypaste.Desktop.Resources.Strings.Missing})",
                Command = new RelayCommand(() =>
                {
                    model.SelectedRecent = vault;
                    _form.FocusForm();
                }),
                [ToolTip.TipProperty] = vault.Location,
            });
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(new MenuItem { Name = "OpenVault", Header = Keypaste.Desktop.Resources.Strings.OpenAVault, Command = model.BrowseCommand });
        menu.Items.Add(new MenuItem { Name = "CreateVault", Header = Keypaste.Desktop.Resources.Strings.CreateAVault, Command = model.StartCreateCommand });
    }

    // The terms of use over the window, to read and never to agree to: agreeing waits for an online service's first use.
    private void OpenTerms(Button link)
    {
        if (_terms is not null || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        _terms = new TermsWindow { DataContext = TermsOfUse.Carried };
        _terms.Closed += (_, _) =>
        {
            _terms = null;
            Dispatcher.UIThread.Post(() => link.Focus(), DispatcherPriority.Background);
        };
        _ = _terms.ShowDialog(owner);
    }

    // A vault opening replaces this screen, and the terms' window must not stand over what comes next.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _terms?.Close();
    }

    // A vault picked in the open panel or dropped here is opened by typing its password, so that is where focus goes.
    private void OnFileChosen(object? sender, EventArgs e) => _form.FocusForm();

    private UnlockViewModel? Model => DataContext as UnlockViewModel;

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // One file, which reads as a vault: the screen lights up only for what it would take. A platform that names the file only at the drop gets no highlight until then.
        var path = FileDragData.SinglePath(e.DataTransfer);
        var takes = Model is { } model && path is not null && _judged.Of(path, model.TakesDrop);
        var unnamed = path is null && !FileDragData.HasMany(e.DataTransfer) && e.DataTransfer.Contains(DataFormat.File);

        e.DragEffects = takes || unnamed ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;

        if (takes)
        {
            Cue.Show(this, UnlockViewModel.DropCaption(path!));
        }
        else
        {
            Cue.Hide();
        }
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        _judged.Forget();
        Cue.Hide();
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        OnDragLeave(sender, e);

        if (FileDragData.SinglePath(e.DataTransfer) is { } path && Model?.TakeDrop(path) == true)
        {
            _form.FocusForm();
        }

        e.Handled = true;
    }
}
