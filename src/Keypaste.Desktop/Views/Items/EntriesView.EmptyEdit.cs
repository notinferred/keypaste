using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.Views.Items;

internal sealed partial class EntriesView
{
    private (Popup Prompt, Control Row, object Field, EntryDetailViewModel Detail)? _emptyEdit;

    private void ShowEmptyEdit(object field)
    {
        if (_window is not { IsActive: true } || _detail is not { } detail || _emptyEdit is not null
            || this.GetVisualDescendants().OfType<Control>().FirstOrDefault(row =>
                row is (FieldRow or Button { Name: "AddItemNote" }) && ReferenceEquals(row.DataContext, field)
                && row.IsEffectivelyVisible && row.IsEffectivelyEnabled) is not { } row
            || this.GetVisualDescendants().OfType<Popup>().FirstOrDefault(popup => popup.Name == "EmptyEditPrompt") is not { } prompt)
        {
            return;
        }

        RevealedValue.HideShown();
        _emptyEdit = (prompt, row, field, detail);
        row.DataContextChanged += DismissEmptyEdit;
        row.DetachedFromVisualTree += DismissEmptyEdit;
        detail.History.PropertyChanged += OnHistoryChanged;
        prompt.PlacementTarget = row.GetVisualDescendants().OfType<FieldCell>().FirstOrDefault(cell => cell.IsEffectivelyVisible)
            ?? row;
        prompt.Child!.DataContext = detail.DescribeEmptyEdit(field);
        prompt.IsOpen = true;
    }

    private void OnHistoryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EntryHistoryViewModel.IsOpen))
        {
            DismissEmptyEdit();
        }
    }

    private void OnEmptyEditOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: { } child } popup && _emptyEdit is { } open)
        {
            Popover.FollowResize(popup, this);
            child.AddHandler(KeyDownEvent, OnEmptyEditKey, RoutingStrategies.Tunnel);
            var byKeyboard = open.Row.Classes.Contains(":focus-visible");
            child.GetVisualDescendants().OfType<Button>().First(button => button.Name == "CancelEmptyEdit")
                .Focus(byKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer);
        }
    }

    private void OnEmptyEditKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DismissEmptyEdit();
        }
        else if (e.Key is Key.Enter or Key.Space && _emptyEdit is { } open)
        {
            // A held Return must not also open Edit after Cancel, or save the edit it just opened.
            RowKeys.WaitForRelease(open.Row, e.Key);
        }
    }

    private void DismissEmptyEdit(object? sender = null, EventArgs? e = null)
    {
        if (_emptyEdit is { } open)
        {
            open.Prompt.IsOpen = false;
        }
    }

    private void OnCancelEmptyEdit(object? sender, RoutedEventArgs e) => DismissEmptyEdit();

    private void OnConfirmEmptyEdit(object? sender, RoutedEventArgs e)
    {
        if (_emptyEdit is { } open && open.Prompt.Child?.DataContext is EmptyEditText prompt)
        {
            DismissEmptyEdit();
            open.Detail.FillEmptyField(open.Field, prompt, () => ReturnToField(open.Row, open.Field, open.Detail));
        }
    }

    private void OnEmptyEditClosed(object? sender, EventArgs e)
    {
        if (_emptyEdit is { } open && ReferenceEquals(open.Prompt, sender))
        {
            _emptyEdit = null;
            open.Row.DataContextChanged -= DismissEmptyEdit;
            open.Row.DetachedFromVisualTree -= DismissEmptyEdit;
            open.Detail.History.PropertyChanged -= OnHistoryChanged;
            open.Prompt.Child!.RemoveHandler(KeyDownEvent, OnEmptyEditKey);
            open.Prompt.Child.DataContext = null;
            open.Prompt.PlacementTarget = null;
            ReturnToField(open.Row, open.Field, open.Detail);
        }
    }

    private bool ReturnToField(Control row, object field, EntryDetailViewModel detail) =>
        _window is { IsActive: true } && _entries?.Detail == detail && !detail.IsEditing && !detail.History.IsOpen
        && ReferenceEquals(row.DataContext, field) && row.IsEffectivelyVisible && row.IsEffectivelyEnabled
        && this.IsVisualAncestorOf(row) && row.Focus(NavigationMethod.Tab);
}
