using System.Windows.Input;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The app's one search box (DESIGN, Title bar and search, DX-037): the search icon, the typed text over its placeholder, and at its end
/// the shortcut that reaches it while at rest, or what its owner adds and × while in use. Every search box is this part with its own
/// placeholder; the title bar's puts its scope pill in <see cref="TextBox.InnerLeftContent"/> and its filter in
/// <see cref="TextBox.InnerRightContent"/>.
/// </summary>
/// <remarks>
/// Its look is its ControlTheme in Theme/Parts/Parts.axaml. Pseudo-classes: <c>:held</c> while <see cref="IsHeld"/>; <c>:active</c> while it
/// holds the keyboard, is held, shows a search or holds text, when its ends show and its shortcut gives way; <c>:keyboard</c> while Tab
/// brought the keyboard to it; <c>:clearable</c> while × has something to clear.
/// </remarks>
internal sealed class SearchField : TextBox
{
    /// <summary>The shortcut that reaches the field from anywhere, shown at its end while it rests.</summary>
    internal static readonly StyledProperty<string?> HintProperty = AvaloniaProperty.Register<SearchField, string?>(nameof(Hint));

    /// <summary>What × runs, its CanExecute saying whether there is anything to clear; without one, × empties the text.</summary>
    internal static readonly StyledProperty<ICommand?> ClearCommandProperty = AvaloniaProperty.Register<SearchField, ICommand?>(nameof(ClearCommand));

    /// <summary>Whether something the field opened, such as its scope menu, holds the keyboard for it, so it is drawn as holding it.</summary>
    internal static readonly StyledProperty<bool> IsHeldProperty = AvaloniaProperty.Register<SearchField, bool>(nameof(IsHeld));

    /// <summary>Whether a search is in effect or the owner's own form is open, so the field keeps its ends showing without the keyboard.</summary>
    internal static readonly StyledProperty<bool> IsEngagedProperty = AvaloniaProperty.Register<SearchField, bool>(nameof(IsEngaged));

    // DESIGN's motion: the ends fade in over 100 ms once the field has grown into use, 60 ms in, and fade out over 100 ms.
    private static readonly TimeSpan _fade = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _fadeDelay = TimeSpan.FromMilliseconds(60);

    private Control[] _ends = [];
    private Control? _hint;
    private Button? _clear;
    private bool _byTab;
    private bool? _shownActive;

    static SearchField()
    {
        TextProperty.Changed.AddClassHandler<SearchField>((field, _) => field.ShowState());
        IsHeldProperty.Changed.AddClassHandler<SearchField>((field, _) => field.ShowState());
        IsEngagedProperty.Changed.AddClassHandler<SearchField>((field, _) => field.ShowState());
        ClearCommandProperty.Changed.AddClassHandler<SearchField>((field, change) => field.Follow(change.OldValue as ICommand, change.NewValue as ICommand));
    }

    public SearchField()
    {
        AddHandler(GotFocusEvent, (_, e) =>
        {
            // Only Tab rings the field: a click, Find and the search shortcut show their focus by its edit line, and a move inside it keeps what it had.
            _byTab = e.NavigationMethod switch
            {
                NavigationMethod.Tab => true,
                NavigationMethod.Pointer => false,
                _ => _byTab,
            };
            ShowState();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            _byTab = false;
            ShowState();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override Type StyleKeyOverride => typeof(SearchField);

    internal string? Hint
    {
        get => GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    internal ICommand? ClearCommand
    {
        get => GetValue(ClearCommandProperty);
        set => SetValue(ClearCommandProperty, value);
    }

    internal bool IsHeld
    {
        get => GetValue(IsHeldProperty);
        set => SetValue(IsHeldProperty, value);
    }

    internal bool IsEngaged
    {
        get => GetValue(IsEngagedProperty);
        set => SetValue(IsEngagedProperty, value);
    }

    /// <summary>Whether × has anything to clear: what <see cref="ClearCommand"/> says, else whether there is text.</summary>
    private bool CanClear => ClearCommand?.CanExecute(null) ?? !string.IsNullOrEmpty(Text);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_clear is not null)
        {
            _clear.Click -= OnClear;
        }

        _clear = e.NameScope.Find<Button>("PART_Clear");
        _hint = e.NameScope.Find<Control>("PART_Hint");
        _ends = [.. new[] { e.NameScope.Find<Control>("PART_InnerLeftContent"), e.NameScope.Find<Control>("PART_InnerRightContent"), _clear }.OfType<Control>()];

        if (_clear is not null)
        {
            _clear.Click += OnClear;
        }

        _shownActive = null;
        ShowState();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsKeyboardFocusWithinProperty)
        {
            _byTab &= IsKeyboardFocusWithin || IsHeld;
            ShowState();
        }
    }

    /// <summary>× clears the search, its command's way or by emptying the text, and leaves the keyboard in the field.</summary>
    private void OnClear(object? sender, RoutedEventArgs e)
    {
        if (ClearCommand is { } clear)
        {
            if (clear.CanExecute(null))
            {
                clear.Execute(null);
            }
        }
        else
        {
            SetCurrentValue(TextProperty, string.Empty);
        }

        Focus(NavigationMethod.Pointer);
        e.Handled = true;
    }

    private void Follow(ICommand? before, ICommand? after)
    {
        if (before is not null)
        {
            before.CanExecuteChanged -= OnCanClearChanged;
        }

        if (after is not null)
        {
            after.CanExecuteChanged += OnCanClearChanged;
        }

        ShowState();
    }

    private void OnCanClearChanged(object? sender, EventArgs e) => ShowState();

    /// <summary>Sets the pseudo-classes, and fades the ends in as the field comes into use and the shortcut out, at once where motion is reduced.</summary>
    private void ShowState()
    {
        var inUse = IsKeyboardFocusWithin || IsHeld;
        var clearable = CanClear;
        var active = inUse || IsEngaged || clearable || !string.IsNullOrEmpty(Text);

        PseudoClasses.Set(":held", IsHeld);
        PseudoClasses.Set(":active", active);
        PseudoClasses.Set(":keyboard", inUse && _byTab);
        PseudoClasses.Set(":clearable", clearable);

        if (active == _shownActive)
        {
            return;
        }

        var moves = _shownActive is not null && !ReducedMotion.IsAsked;
        _shownActive = active;
        var fadeIn = new DoubleTransition { Property = OpacityProperty, Duration = _fade, Delay = _fadeDelay };
        var fadeOut = new DoubleTransition { Property = OpacityProperty, Duration = _fade };

        foreach (var end in _ends)
        {
            end.Transitions = moves ? [active ? fadeIn : fadeOut] : null;
            end.Opacity = active ? 1 : 0;
            end.IsHitTestVisible = active;
            KeyboardNavigation.SetTabNavigation(end, active ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
        }

        if (_hint is not null)
        {
            _hint.Transitions = moves ? [fadeOut] : null;
            _hint.Opacity = active ? 0 : 1;
        }
    }
}
