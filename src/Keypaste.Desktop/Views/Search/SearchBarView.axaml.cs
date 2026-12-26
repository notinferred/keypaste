using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Search;

/// <summary>
/// The title bar's search: the keys its field answers, its dropdown coming and going, and the filter form in the dropdown's place.
/// </summary>
internal sealed partial class SearchBarView : UserControl
{
    // DESIGN's motion: things enter in 150 ms on 0,0,0,1 and leave in 100 ms on 0.3,0,1,1, sliding 4px unless motion is reduced.
    private static readonly TimeSpan _enter = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan _leave = TimeSpan.FromMilliseconds(100);
    private static readonly SplineEasing _entering = new(0, 0, 0, 1);
    private static readonly SplineEasing _leaving = new(0.3, 0, 1, 1);

    /// <summary>How far under the field the menu and the filter hang, as the drawings hang them (A13, A14).</summary>
    internal static double MenuGap => Token.Of<double>("KpSearchMenuGap");

    /// <summary>How far the menu and the filter start outside the field, as the drawings hang them (A13, A14).</summary>
    internal static double MenuReach => Token.Of<double>("KpSearchMenuReach");

    /// <summary>How wide the menu and the filter are, unless the bar is narrower (A13, A14).</summary>
    internal static double MenuWidth => Token.Of<double>("KpSearchMenuWidth");

    /// <summary>How far the bar is drawn inside this control on every side, the room its focus ring takes.</summary>
    private static double RingRoom => Token.Of<Thickness>("KpSearchRingRoom").Left;

    private readonly SearchField _field;
    private readonly Popup _popup;
    private readonly Popup _filterPopup;
    private readonly Button _scope;
    private readonly Border _dropdown;
    private readonly TranslateTransform _slide;
    private SearchBarViewModel? _bar;
    private int _closing;
    private bool _menuFromField;

    public SearchBarView()
    {
        AvaloniaXamlLoader.Load(this);
        _field = this.FindControl<SearchField>(ShellView.SearchName)!;
        _popup = this.FindControl<Popup>("DropdownPopup")!;
        _filterPopup = this.FindControl<Popup>("FilterPopup")!;
        _scope = this.FindControl<Button>("Scope")!;
        _dropdown = this.FindControl<Border>("Dropdown")!;
        _slide = (TranslateTransform)_dropdown.RenderTransform!;

        foreach (var popup in new[] { _popup, _filterPopup })
        {
            popup.Opened += (_, _) =>
            {
                if (Parent is Control title)
                {
                    Popover.FollowResize(popup, title);
                }
            };
        }

        _field.AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        // The text holds the keyboard, not the scope or filter at its ends, whose focus bubbles through the field.
        _field.GotFocus += (_, _) => SetFocused(_field.IsFocused);
        _field.LostFocus += (_, _) => SetFocused(_field.IsFocused);
        SizeChanged += (_, _) => FitTo();
        _scope.SizeChanged += (_, _) => FitTo();
        this.FindControl<Button>("FilterButton")!.Click += (_, _) => OpenFilter();
        this.FindControl<Border>("FilterPanel")!.AddHandler(KeyDownEvent, OnFilterKeyDown);
        AddHandler(KeyDownEvent, OnFilterKeyDown);

        _scope.AddHandler(PointerPressedEvent, (_, _) => _menuFromField = _field.IsFocused, RoutingStrategies.Tunnel, handledEventsToo: true);
        var menu = (FlyoutBase)_scope.Flyout!;
        menu.Opened += (_, _) => SetScopeMenuOpen(true);
        menu.Closed += (_, _) => SetScopeMenuOpen(false);
    }


    /// <summary>The bar's full width, in use.</summary>
    private double FullWidth => Math.Max(0, Bounds.Width - (2 * RingRoom));

    /// <summary>
    /// A press anywhere in the window outside the bar and what it opened ends the search's hold on the keyboard, so its dropdown closes
    /// and what the search shortcut began ends without a copy; the press still does what it presses, and moves the keyboard nowhere else.
    /// </summary>
    internal void LetGoUnlessOwn(Visual pressed)
    {
        if (_field.IsFocused && !pressed.GetSelfAndVisualAncestors().Contains(this) && !((pressed as ILogical)?.GetSelfAndLogicalAncestors().Contains(this) ?? false))
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        }
    }

    /// <summary>
    /// Keeps the bar's controls inside it at any width, as a long language or a narrow window leaves it: the scope's name takes at most a
    /// third of the bar, trimming, its full name still its tooltip and accessible name. The dropdown and the filter form hang under the
    /// field from its start, no wider than a narrow bar.
    /// </summary>
    private void FitTo()
    {
        this.FindControl<TextBlock>("ScopeLabel")!.MaxWidth = Math.Max(Token.Of<double>("KpSearchScopeLeastWidth"), (FullWidth / 3) - Token.Of<double>("KpSearchScopeSides"));

        foreach (var popup in new[] { _popup, _filterPopup })
        {
            popup.HorizontalOffset = RingRoom - MenuReach;
            popup.VerticalOffset = MenuGap - RingRoom;
        }

        _popup.Width = Math.Min(MenuWidth, FullWidth + (2 * MenuReach));
        _filterPopup.Width = _popup.Width;
    }

    /// <summary>The filter button opens its form in the dropdown's place, the keyboard in its Title.</summary>
    private void OpenFilter()
    {
        if (_bar is null)
        {
            return;
        }

        FitFormToWindow();
        _bar.IsFilterOpen = true;
        Dispatcher.UIThread.Post(
            () => this.FindControl<Border>("FilterPanel")!.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Name == "FormTitle")?.Focus(NavigationMethod.Directional),
            DispatcherPriority.Loaded);
    }

    /// <summary>The form is no taller than the window leaves under the bar, less the room its shadow takes, so its footer always shows and its rows scroll.</summary>
    private void FitFormToWindow()
    {
        if (TopLevel.GetTopLevel(this) is { } window && this.TranslatePoint(new Point(0, Bounds.Height), window) is { } barFoot)
        {
            this.FindControl<Border>("FilterPanel")!.MaxHeight = Math.Max(Token.Of<double>("KpSearchFilterLeastHeight"), window.Bounds.Height - barFoot.Y - Token.Of<double>("KpSearchFilterFootRoom"));
        }
    }

    /// <summary>Escape in the filter form, a choice's own list closed, closes it and gives the field the keyboard back.</summary>
    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _bar is { IsFilterOpen: true } bar)
        {
            e.Handled = true;
            bar.IsFilterOpen = false;
            _field.Focus(NavigationMethod.Directional);
        }
    }

    /// <summary>The scope menu gives the dropdown way while open; as a menu opened from the field closes, the field takes the keyboard back, so the dropdown returns.</summary>
    private void SetScopeMenuOpen(bool open)
    {
        if (_bar is null)
        {
            return;
        }

        _bar.IsScopeMenuOpen = open;

        if (!open && _menuFromField)
        {
            _menuFromField = false;
            _field.Focus(NavigationMethod.Pointer);
        }

        ShowState();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_bar is not null)
        {
            _bar.PropertyChanged -= OnBarChanged;
        }

        _bar = DataContext as SearchBarViewModel;

        if (_bar is not null)
        {
            _bar.PropertyChanged += OnBarChanged;
            _bar.IsFocused = _field.IsFocused;
        }

        ShowState();
    }

    private void SetFocused(bool focused)
    {
        if (_bar is not null)
        {
            _bar.IsFocused = focused;
        }
    }

    private void OnBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchBarViewModel.IsDropdownOpen))
        {
            ShowDropdown(_bar?.IsDropdownOpen == true);
        }

        // A search run or put back writes the whole field, so the caret goes to its end, where typing goes on.
        if (e.PropertyName == nameof(SearchBarViewModel.Query))
        {
            Dispatcher.UIThread.Post(() => _field.CaretIndex = _field.Text?.Length ?? 0);
        }

        // What was last said may name an item of a vault that has locked, so the window's live text lets go of it too.
        if (e.PropertyName == nameof(SearchBarViewModel.Announcement) && _bar?.Announcement.Length == 0)
        {
            Announcer.ClearReport(this.FindControl<Border>("SearchAnnouncer")!);
        }

        if (e.PropertyName is nameof(SearchBarViewModel.IsDropdownOpen) or nameof(SearchBarViewModel.IsFilterOpen) or nameof(SearchBarViewModel.IsSearching) or nameof(SearchBarViewModel.Text) or nameof(SearchBarViewModel.HasSearch))
        {
            ShowState();
        }
    }

    /// <summary>
    /// The field is drawn holding the keyboard while its scope menu is open, and keeps its scope, filter and × showing while its filter
    /// form is open or a search is in effect.
    /// </summary>
    private void ShowState()
    {
        if (_bar is not { } bar)
        {
            return;
        }

        _field.IsHeld = bar.IsScopeMenuOpen;
        _field.IsEngaged = bar.IsFilterOpen || bar.IsSearching;
    }

    private void ShowDropdown(bool open)
    {
        _closing++;

        if (open)
        {
            _dropdown.IsHitTestVisible = true;

            if (_popup.IsOpen && _dropdown.Opacity > 0)
            {
                _dropdown.Opacity = 1;
                return;
            }

            _dropdown.Transitions = null;
            _slide.Transitions = null;
            _dropdown.Opacity = 0;
            _slide.Y = ReducedMotion.IsAsked ? 0 : -Token.Of<double>("KpEnterRise");
            _popup.IsOpen = true;
            _dropdown.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = _enter, Easing = _entering }];
            _slide.Transitions = [new DoubleTransition { Property = TranslateTransform.YProperty, Duration = _enter, Easing = _entering }];
            Dispatcher.UIThread.Post(
                () =>
                {
                    _dropdown.Opacity = 1;
                    _slide.Y = 0;
                },
                DispatcherPriority.Render);
            return;
        }

        if (!_popup.IsOpen)
        {
            return;
        }

        // Fading out, it takes no press, so a click meant for what lies under it lands there.
        _dropdown.IsHitTestVisible = false;
        var closing = _closing;
        _dropdown.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = _leave, Easing = _leaving }];
        _dropdown.Opacity = 0;
        DispatcherTimer.RunOnce(
            () =>
            {
                if (closing == _closing)
                {
                    _popup.IsOpen = false;
                }
            },
            _leave);
    }

    /// <summary>
    /// ↑ and ↓ move through the suggestions, or with the dropdown closed over a search's results, through the list; Return opens or
    /// searches and ⌘↩ copies; Escape clears, then leaves; handing back, ⇧⌘C and ⌘T copy the username and code.
    /// </summary>
    private async void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        // A key pressed on the scope or the filter at the field's ends is theirs, though it tunnels through the field.
        if (_bar is not { } bar || e.Source != _field)
        {
            return;
        }

        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        switch (e.Key)
        {
            case Key.Down or Key.Up when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;

                if (!bar.IsDropdownOpen && bar.IsSearching && Items() is { } list && list.ChooseFromSearch(e.Key, e.KeyModifiers))
                {
                    return;
                }

                bar.MoveActive(e.Key == Key.Down ? 1 : -1);
                return;
            case Key.Enter when e.KeyModifiers == command:
                e.Handled = true;
                await bar.ReturnAsync(command: true).ConfigureAwait(true);
                return;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;

                if (!bar.IsDropdownOpen && bar.ShowsWhatIsTyped && Items() is { } shown)
                {
                    shown.ChooseFromSearch(Key.Enter, KeyModifiers.None);
                    return;
                }

                await bar.ReturnAsync(command: false).ConfigureAwait(true);
                return;
            case Key.Escape:
                e.Handled = true;

                if (!bar.Escape())
                {
                    Leave();
                }

                return;
            case Key.C when e.KeyModifiers == (command | KeyModifiers.Shift) && bar.HandsBack:
                e.Handled = true;
                await bar.CopyChosenAsync(SearchCopy.Username).ConfigureAwait(true);
                return;
            case Key.T when e.KeyModifiers == command && bar.HandsBack:
                e.Handled = true;
                await bar.CopyChosenAsync(SearchCopy.OneTimeCode).ConfigureAwait(true);
                return;
        }
    }

    private EntriesView? Items() => TopLevel.GetTopLevel(this)?.GetVisualDescendants().OfType<EntriesView>().FirstOrDefault();

    /// <summary>Escape with nothing left to clear leaves the field for Items' list.</summary>
    private void Leave()
    {
        var rows = Items()?.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(list => list.Name == "Rows" && list.IsEffectivelyVisible);
        var row = rows is null ? null : rows.ContainerFromItem(rows.SelectedItem ?? new object()) ?? rows.ContainerFromIndex(0);

        // Away from Items, the sidebar's or the rail's chosen row takes it, as Tab would reach them.
        row ??= TopLevel.GetTopLevel(this)?.GetVisualDescendants().OfType<ListBoxItem>()
            .FirstOrDefault(item => item is { IsSelected: true, IsEffectivelyVisible: true } && item.FindAncestorOfType<ListBox>()?.Name is "Nav" or "RailNav");
        row?.Focus(NavigationMethod.Directional);
    }
}
