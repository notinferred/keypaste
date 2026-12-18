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
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Search;

/// <summary>
/// The title bar's search: narrower at rest and growing to its full width in use, the keys its field answers, its dropdown coming and
/// going, and the filter form in the dropdown's place.
/// </summary>
internal sealed partial class SearchBarView : UserControl
{
    // DESIGN's motion: things enter in 150 ms on 0,0,0,1 and leave in 100 ms on 0.3,0,1,1, sliding 4px unless motion is reduced.
    private static readonly TimeSpan _enter = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan _leave = TimeSpan.FromMilliseconds(100);
    private static readonly SplineEasing _entering = new(0, 0, 0, 1);
    private static readonly SplineEasing _leaving = new(0.3, 0, 1, 1);

    // DESIGN's search: the bar grows in 160 ms on 0.2,0.8,0.2,1, its pill and end buttons fading in over the last 100 ms, and runs back in 120 ms.
    private static readonly TimeSpan _grow = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan _shrink = TimeSpan.FromMilliseconds(120);
    private static readonly SplineEasing _growing = new(0.2, 0.8, 0.2, 1);

    /// <summary>The least width the bar is centred at; narrower, it fills the room it has rather than shrink further.</summary>
    internal const double LeastCentredWidth = 360;

    /// <summary>How far under the field the menu and the filter hang, as the drawings hang them (A13, A14).</summary>
    internal const double MenuGap = 3;

    /// <summary>How far the menu and the filter reach past the field at each side, as the drawings hang them (A13, A14).</summary>
    internal const double MenuReach = 2;

    /// <summary>How far the bar is drawn inside this control on every side, the room its focus ring takes.</summary>
    private const double _ringRoom = 4;

    private readonly TextBox _field;
    private readonly Popup _popup;
    private readonly Popup _filterPopup;
    private readonly Panel _barPanel;
    private readonly Panel _frame;
    private readonly Button _scope;
    private readonly Border _dropdown;
    private readonly TranslateTransform _slide;
    private readonly Control[] _ends;
    private readonly Control[] _fieldParts;
    private readonly Control _restFace;
    private SearchBarViewModel? _bar;
    private int _closing;
    private bool? _full;
    private bool _byKeyboard;
    private bool _menuFromField;

    public SearchBarView()
    {
        AvaloniaXamlLoader.Load(this);
        _field = this.FindControl<TextBox>(ShellView.SearchName)!;
        _popup = this.FindControl<Popup>("DropdownPopup")!;
        _filterPopup = this.FindControl<Popup>("FilterPopup")!;
        _barPanel = this.FindControl<Panel>("Bar")!;
        _frame = this.FindControl<Panel>("Frame")!;
        _scope = this.FindControl<Button>("Scope")!;
        _dropdown = this.FindControl<Border>("Dropdown")!;
        _slide = (TranslateTransform)_dropdown.RenderTransform!;
        _ends = [_scope, this.FindControl<Button>("FilterButton")!, this.FindControl<Button>("Go")!];
        _fieldParts = [this.FindControl<Control>("FieldIcon")!, _field];
        _restFace = this.FindControl<Control>("RestFace")!;

        _field.AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        _field.GotFocus += (_, _) => SetFocused(true);
        _field.LostFocus += (_, _) => SetFocused(false);
        AddHandler(GotFocusEvent, (_, e) =>
        {
            // Only Tab rings the bar: a click, Find and the search shortcut show their focus by the bar growing, and a move inside the bar keeps what it had.
            _byKeyboard = e.NavigationMethod switch
            {
                NavigationMethod.Tab => true,
                NavigationMethod.Pointer => false,
                _ => _byKeyboard,
            };
            ShowState();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        SizeChanged += (_, _) => FitTo();
        _scope.SizeChanged += (_, _) => FitTo();
        this.FindControl<Border>("Box")!.PointerPressed += (_, _) => _field.Focus(NavigationMethod.Pointer);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            _byKeyboard = false;
            ShowState();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        this.FindControl<ItemsControl>("SuggestionRows")!.AddHandler(TappedEvent, OnSuggestionTapped);
        this.FindControl<Button>("FilterButton")!.Click += (_, _) => OpenFilter();
        this.FindControl<Border>("FilterPanel")!.AddHandler(KeyDownEvent, OnFilterKeyDown);
        AddHandler(KeyDownEvent, OnFilterKeyDown);

        _scope.AddHandler(PointerPressedEvent, (_, _) => _menuFromField = _field.IsFocused, RoutingStrategies.Tunnel, handledEventsToo: true);
        var menu = (FlyoutBase)_scope.Flyout!;
        menu.Opened += (_, _) => SetScopeMenuOpen(true);
        menu.Closed += (_, _) => SetScopeMenuOpen(false);
    }


    /// <summary>The bar's full width, in use.</summary>
    private double FullWidth => Math.Max(0, Bounds.Width - (2 * _ringRoom));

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
    /// third of the bar, trimming, its full name still its tooltip and accessible name. The dropdown and the filter form hang from where
    /// typed text starts to the bar's right end, and the bar at rest is the pill's width narrower on each side.
    /// </summary>
    private void FitTo()
    {
        this.FindControl<TextBlock>("ScopeLabel")!.MaxWidth = Math.Max(24, (FullWidth / 3) - 30);

        foreach (var popup in new[] { _popup, _filterPopup })
        {
            popup.HorizontalOffset = MenuReach - _ringRoom;
            popup.VerticalOffset = MenuGap - _ringRoom;
        }

        _popup.Width = Math.Max(0, FullWidth + (2 * MenuReach));
        _filterPopup.Width = _popup.Width;

        if (_full is { } full)
        {
            Grow(full, animate: false);
        }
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
            this.FindControl<Border>("FilterPanel")!.MaxHeight = Math.Max(160, window.Bounds.Height - barFoot.Y - 24);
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsKeyboardFocusWithinProperty)
        {
            _byKeyboard &= IsKeyboardFocusWithin;
            ShowState();
        }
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

        if (e.PropertyName is nameof(SearchBarViewModel.IsDropdownOpen) or nameof(SearchBarViewModel.IsFilterOpen) or nameof(SearchBarViewModel.IsSearching) or nameof(SearchBarViewModel.Text) or nameof(SearchBarViewModel.HasSearch))
        {
            ShowState();
        }
    }

    /// <summary>
    /// The bar in use, holding the keyboard or with its menu or filter open, is darker, and ringed when Tab brought it there; it is
    /// full width while in use, while a search shows and while it holds typed text, and rests narrower otherwise.
    /// </summary>
    private void ShowState()
    {
        if (_bar is not { } bar)
        {
            return;
        }

        var inUse = IsKeyboardFocusWithin || bar.IsScopeMenuOpen || bar.IsFilterOpen;

        // The edit line marks where typing goes: the field, or the scope menu it opened; the filter's own fields draw theirs (A14).
        _barPanel.Classes.Set("focused", _field.IsKeyboardFocusWithin || bar.IsScopeMenuOpen);
        _barPanel.Classes.Set("keyboard", inUse && _byKeyboard);
        _barPanel.Classes.Set("dropped", bar.IsDropdownOpen || bar.IsFilterOpen);
        _barPanel.Classes.Set("searching", bar.HasSearch);

        var full = inUse || bar.IsSearching || bar.Text.Trim().Length > 0;

        if (full != _full)
        {
            Grow(full, animate: _full is not null);
        }
    }

    /// <summary>Grows the bar to its full width with its pill and end buttons, or runs it back to rest; at once where motion is reduced.</summary>
    private void Grow(bool full, bool animate)
    {
        _full = full;
        var moves = animate && !ReducedMotion.IsAsked;
        var fadeIn = new DoubleTransition { Property = OpacityProperty, Duration = _leave, Delay = _grow - _leave };
        var fadeOut = new DoubleTransition { Property = OpacityProperty, Duration = _leave };

        _frame.Transitions = moves ? [new ThicknessTransition { Property = MarginProperty, Duration = full ? _grow : _shrink, Easing = full ? _growing : _leaving }] : null;
        _frame.Margin = default;

        foreach (var end in _ends)
        {
            end.Transitions = moves ? [full ? fadeIn : fadeOut] : null;
            end.Opacity = full ? 1 : 0;
            end.IsHitTestVisible = full;
            KeyboardNavigation.SetIsTabStop(end, full);
        }

        foreach (var part in _fieldParts)
        {
            part.Transitions = moves ? [full ? fadeIn : fadeOut] : null;
            part.Opacity = full ? 1 : 0;
        }

        _restFace.Transitions = moves ? [fadeOut] : null;
        _restFace.Opacity = full ? 0 : 1;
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

            // It enters once the bar has grown, so it hangs from the bar's full width.
            var growing = !ReducedMotion.IsAsked && _frame.Margin != default;
            _dropdown.Transitions = null;
            _slide.Transitions = null;
            _dropdown.Opacity = 0;
            _slide.Y = ReducedMotion.IsAsked ? 0 : -4;
            _popup.IsOpen = true;
            var delay = growing ? _grow : TimeSpan.Zero;
            _dropdown.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = _enter, Delay = delay, Easing = _entering }];
            _slide.Transitions = [new DoubleTransition { Property = TranslateTransform.YProperty, Duration = _enter, Delay = delay, Easing = _entering }];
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

    /// <summary>A suggestion pressed chooses it; its end button does its own thing.</summary>
    private void OnSuggestionTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if ((source as StyledElement)?.DataContext is SearchSuggestion suggestion && _bar is not null)
        {
            _bar.ChooseCommand.Execute(suggestion);
            e.Handled = true;
        }
    }

    /// <summary>
    /// ↑ and ↓ move through the suggestions, or with the dropdown closed over a search's results, through the list; Return opens or
    /// searches and ⌘↩ copies; Escape clears, then leaves; handing back, ⇧⌘C and ⌘T copy the username and code.
    /// </summary>
    private async void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (_bar is not { } bar)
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
