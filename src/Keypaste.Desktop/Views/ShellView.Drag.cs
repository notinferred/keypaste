using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

/// <summary>What the shell takes from a drag: a file from anywhere, and items from the list onto a folder.</summary>
internal sealed partial class ShellView
{
    private readonly FileDragData.Judged<FileDrop?> _judged = new();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.Handled = true;

        if (e.DataTransfer.Contains(EntriesView.ItemsFormat))
        {
            OverFolder(e);
            return;
        }

        var path = FileDragData.SinglePath(e.DataTransfer);
        var drop = path is null || _shell is not { } shell ? null : _judged.Of(path, shell.OfferFile);

        if (drop is null)
        {
            Cue.Hide();
            var unnamed = path is null && !FileDragData.HasMany(e.DataTransfer) && e.DataTransfer.Contains(DataFormat.File);
            e.DragEffects = unnamed ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }

        Cue.Show(drop.OnItem ? this.FindControl<Control>("ContentArea")!.GetVisualDescendants().OfType<ContentControl>().FirstOrDefault(pane => pane.Name == "EntryPane" && pane.IsEffectivelyVisible) ?? this : this.FindControl<Control>("ContentArea")!, drop.Caption);
        e.DragEffects = DragDropEffects.Copy;
    }

    /// <summary>Items dragged from the list: a folder of their vault under the pointer is framed with what dropping does, and the rail opens a narrow window's sidebar.</summary>
    private void OverFolder(DragEventArgs e)
    {
        if (_shell is not { } shell)
        {
            return;
        }

        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().Any(visual => visual is Control { Name: "Rail" }) == true)
        {
            shell.OpenSidebarOverlay();
        }

        if (FolderUnder(e) is { DataContext: FolderRow row } folder && shell.DropCaption(row) is { } caption)
        {
            Cue.Show(folder, caption);
            e.DragEffects = DragDropEffects.Move;
            return;
        }

        Cue.Hide();
        e.DragEffects = DragDropEffects.None;
    }

    /// <summary>The sidebar's folder row under the pointer, or null.</summary>
    private static ListBoxItem? FolderUnder(DragEventArgs e) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault(item => item.DataContext is FolderRow);

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        _judged.Forget();
        Cue.Hide();
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        _judged.Forget();
        Cue.Hide();

        if (e.DataTransfer.Contains(EntriesView.ItemsFormat))
        {
            if (FolderUnder(e) is { } folder && _shell is { } over)
            {
                _ = over.DropOnAsync((FolderRow)folder.DataContext!);
            }

            return;
        }

        if (FileDragData.SinglePath(e.DataTransfer) is { } path && _shell is { } shell)
        {
            // Judged again, since the screen may have changed under a long drag.
            if (shell.OfferFile(path) is { } drop)
            {
                drop.Take();
            }
            else
            {
                shell.RefuseFile(path);
            }
        }
    }
}
