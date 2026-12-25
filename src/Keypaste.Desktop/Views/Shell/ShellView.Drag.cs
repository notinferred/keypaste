using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Items;

namespace Keypaste.Desktop.Views.Shell;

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

        if (path is null || !CueFile(path))
        {
            var unnamed = path is null && !FileDragData.HasMany(e.DataTransfer) && e.DataTransfer.Contains(DataFormat.File);
            e.DragEffects = unnamed ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Copy;
    }

    /// <summary>Frames where a file dragged over the window would land and says what dropping it does; false, cueing nothing, for a file the window takes no way.</summary>
    internal bool CueFile(string path)
    {
        if (_shell is not { } shell || _judged.Of(path, shell.OfferFile) is not { } drop)
        {
            Cue.Hide();
            return false;
        }

        var area = this.FindControl<Control>("ContentArea")!;
        Cue.Show(drop.OnItem ? area.GetVisualDescendants().OfType<ContentControl>().FirstOrDefault(pane => pane.Name == "EntryPane" && pane.IsEffectivelyVisible) ?? this : area, drop.Caption, drop.Icon, words: Path.GetFileName(path));
        return true;
    }

    /// <summary>Items dragged from the list: a folder of their vault under the pointer is framed with what dropping does.</summary>
    private void OverFolder(DragEventArgs e)
    {
        if (_shell is not { } shell)
        {
            return;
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
        var shown = _judged.Last;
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
            // A long drag can outlive the draft its cue named. A platform that first names the file here has no cue to compare.
            if (shell.OfferFile(path) is { } drop && (shown is null || ReferenceEquals(shown.Draft, drop.Draft)))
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
