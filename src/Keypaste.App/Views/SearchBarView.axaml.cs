using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

/// <summary>The title bar's search: the keys its field answers, and its dropdown coming and going.</summary>
internal sealed partial class SearchBarView : UserControl
{
    // DESIGN's motion: things enter in 150 ms on 0,0,0,1 and leave in 100 ms on 0.3,0,1,1, sliding 4px unless motion is reduced.
    private static readonly TimeSpan _enter = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan _leave = TimeSpan.FromMilliseconds(100);
    private static readonly SplineEasing _entering = new(0, 0, 0, 1);
    private static readonly SplineEasing _leaving = new(0.3, 0, 1, 1);

    /// <summary>The least width the bar is centred at; narrower, it fills the room it has rather than shrink further.</summary>
    internal const double LeastCentredWidth = 360;

    private readonly TextBox _field;
    private readonly Popup _popup;
    private readonly Border _box;
    private readonly Border _dropdown;
    private readonly TranslateTransform _slide;
    private SearchBarViewModel? _bar;
    private int _closing;

    public SearchBarView()
    {
        AvaloniaXamlLoader.Load(this);
        _field = this.FindControl<TextBox>(ShellView.SearchName)!;
        _popup = this.FindControl<Popup>("DropdownPopup")!;
        _box = this.FindControl<Border>("Box")!;
        _dropdown = this.FindControl<Border>("Dropdown")!;
        _slide = (TranslateTransform)_dropdown.RenderTransform!;

        _field.AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Tunnel);
        _field.GotFocus += (_, _) => SetFocused(true);
        _field.LostFocus += (_, _) => SetFocused(false);
        _box.SizeChanged += (_, e) => FitTo(e.NewSize.Width);
        this.FindControl<ItemsControl>("SuggestionRows")!.AddHandler(TappedEvent, OnSuggestionTapped);
        ((PopupFlyoutBase)this.FindControl<Button>("FilterButton")!.Flyout!).Opening += (_, _) => _bar?.OpenFilter();
    }

    /// <summary>
    /// Keeps the bar's controls inside it at any width, as a long language or a narrow window leaves it: under 360 the hint goes, and the
    /// scope's name takes at most a third of the bar, trimming, its full name still its tooltip and accessible name.
    /// </summary>
    private void FitTo(double width)
    {
        _popup.Width = width;
        this.FindControl<Panel>("Bar")!.Classes.Set("narrow", width < 360);
        this.FindControl<TextBlock>("ScopeLabel")!.MaxWidth = Math.Max(24, (width / 3) - 30);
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
    }

    private void ShowDropdown(bool open)
    {
        _closing++;

        if (open)
        {
            if (_popup.IsOpen && _dropdown.Opacity > 0)
            {
                _dropdown.Opacity = 1;
                return;
            }

            _popup.Width = _box.Bounds.Width;
            _dropdown.Transitions = null;
            _slide.Transitions = null;
            _dropdown.Opacity = 0;
            _slide.Y = ReducedMotion.IsAsked ? 0 : -4;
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

                if (!bar.IsDropdownOpen && bar.GoClears && Items() is { } shown)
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
