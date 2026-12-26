using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Views.Items;

internal sealed partial class EntriesView
{
    // The row the open question before a deletion is about.
    private Control? _askedRow;
    private Control? _question;

    // What the window can show over its content, such as the wait for a security key.
    private List<Control> _covers = [];

    // Cancel holds the keyboard, so a second press of Return deletes nothing.
    private void OnDeleteFieldOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: { } ask, PlacementTarget: { } row } popup)
        {
            _askedRow = row;
            _question = ask;
            row.Classes.Add("asked");
            Popover.FollowResize(popup, this);
            RowKeys.WaitForHeld(ask);
            var drawn = row.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;

            // The keyboard's move would otherwise scroll the pane, and its row away from the question.
            ask.AddHandler(RequestBringIntoViewEvent, StayInPlace);
            ask.AddHandler(KeyDownEvent, OnKeyWhileDeleting);

            // Its command turns on only after the popup opened.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (_question == ask)
                    {
                        _turn.Take(() => FocusKeepField(ask, drawn));
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    private static void FocusKeepField(Control question, NavigationMethod how) =>
        question.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "KeepField")?.Focus(how);

    /// <summary>Has the question hold the keyboard while the deletion it confirmed is saved, and gives it back to Cancel if the field was not deleted.</summary>
    private void WaitForDeletion()
    {
        if (_question is not { } question)
        {
            return;
        }

        if (_detail is { IsDeletingField: true })
        {
            HeldKeys.HaveAnswered(question);
            question.Focusable = true;
            _turn.Take(() => question.Focus());
            WatchCovers();
        }
        else
        {
            // A deletion refused at once ends before it was ever said to run, and Cancel gets the keyboard then too.
            question.Focusable = true;

            // After the command turns its buttons on again.
            Dispatcher.UIThread.Post(HoldQuestion, DispatcherPriority.Input);
        }
    }

    // What covers the question has the keyboard, and as it goes this runs again.
    private void HoldQuestion()
    {
        if (_question is { Focusable: true })
        {
            _turn.Take(() =>
            {
                if (_question is not { Focusable: true } question || IsCovered || !(question.IsKeyboardFocusWithin || HasNoKeyboard(question)))
                {
                    return;
                }

                if (_detail is { IsDeletingField: true })
                {
                    question.Focus();
                    return;
                }

                FocusKeepField(question, _held is { Keyboard.IsShown: false } ? NavigationMethod.Pointer : NavigationMethod.Tab);
                question.Focusable = false;
                _held = null;
            });
        }
    }

    private static bool HasNoKeyboard(Control question) => TopLevel.GetTopLevel(question)?.FocusManager?.GetFocusedElement() is null;

    private bool IsCovered => _covers.Exists(cover => cover.IsVisible);

    // A popup is drawn over all the window's content, so what covers that content would lie under the question.
    private void WatchCovers()
    {
        ForgetCovers();

        if (this.GetVisualAncestors().OfType<Panel>().FirstOrDefault(WindowSheet.GetHostsSheets) is { } host)
        {
            _covers = [.. host.Children.SkipWhile(child => !child.IsVisualAncestorOf(this)).Skip(1).Where(child => child.Classes.Contains("backdrop"))];
            _covers.ForEach(cover => cover.PropertyChanged += OnCoverChanged);
        }

        GiveWay();
    }

    private void ForgetCovers()
    {
        _covers.ForEach(cover => cover.PropertyChanged -= OnCoverChanged);
        _covers = [];
    }

    private void OnCoverChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            GiveWay();
            Dispatcher.UIThread.Post(HoldQuestion, DispatcherPriority.Input);
        }
    }

    // Not hidden, since it holds the keyboard until Tab goes to what covers it.
    private void GiveWay()
    {
        if (_question is { } question)
        {
            question.Opacity = IsCovered ? 0 : 1;
            question.IsHitTestVisible = !IsCovered;

            // The layer that takes clicks outside a popup, a border beside the window's content, which Avalonia gives no public name.
            var layers = this.GetVisualAncestors().OfType<VisualLayerManager>().SelectMany(manager => manager.GetVisualChildren()).OfType<Border>();

            foreach (var outside in layers.Where(layer => !layer.IsVisualAncestorOf(this)))
            {
                outside.IsHitTestVisible = !IsCovered;
            }
        }
    }

    // With its buttons off, a key would reach the window behind the question.
    private void OnKeyWhileDeleting(object? sender, KeyEventArgs e)
    {
        if (sender is Control { Focusable: true })
        {
            if (e.Key == Key.Tab)
            {
                _covers.Where(cover => cover.IsVisible).SelectMany(cover => cover.GetVisualDescendants().OfType<Control>())
                    .FirstOrDefault(control => control is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })?.Focus(NavigationMethod.Tab);
            }

            e.Handled = true;
        }
    }

    private static void StayInPlace(object? sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    private void OnDeleteFieldClosed(object? sender, EventArgs e)
    {
        if (sender is not Popup popup || _askedRow is not { } row)
        {
            return;
        }

        ForgetCovers();
        GiveWay();
        _askedRow = null;
        _question = null;
        row.Classes.Remove("asked");
        _turn.Forget();

        if (popup.Child is { } ask)
        {
            ask.RemoveHandler(RequestBringIntoViewEvent, StayInPlace);
            ask.RemoveHandler(KeyDownEvent, OnKeyWhileDeleting);
            ask.Focusable = false;
        }

        if (_detail is not { } detail)
        {
            return;
        }

        detail.CancelRemoveFieldCommand.Execute(null);

        if (row.DataContext is { } field)
        {
            _turn.Take(() => ReturnToField(row, field, detail));
        }

        if (_held is not null)
        {
            Dispatcher.UIThread.Post(() => _turn.Take(ReturnKeyboard), DispatcherPriority.Loaded);
        }
    }
}
