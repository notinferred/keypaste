using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Metadata;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A sheet over the whole window, as DESIGN's sheet is drawn (DX-029): its scrim covers the window and its box sits centred 84 down,
/// whatever part of the window the view declaring it fills. Its <see cref="Sheet"/> sits in a <c>Border.backdrop</c> named as this control
/// is and shown while <see cref="IsOpen"/>: in the panel the window marks with <see cref="HostsSheetsProperty"/>, the shell's, just over its
/// first child and under the shell's own dialogs and toasts, or where it is declared when no ancestor is marked, as a view shown alone
/// draws it.
/// </summary>
/// <remarks>
/// The sheet keeps this control's data context, and the view's names resolve in it as before; a binding in it reaches the view by name
/// (<c>#Name</c>), since <c>$parent</c> walks the panel that hosts it, not the view.
/// </remarks>
internal sealed class WindowSheet : Control
{
    internal static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<WindowSheet, bool>(nameof(IsOpen));

    internal static readonly StyledProperty<Control?> SheetProperty = AvaloniaProperty.Register<WindowSheet, Control?>(nameof(Sheet));

    internal static readonly StyledProperty<bool> TakesKeyboardProperty = AvaloniaProperty.Register<WindowSheet, bool>(nameof(TakesKeyboard));

    /// <summary>Marks the panel that spans the window, where every sheet of the views inside it is shown.</summary>
    public static readonly AttachedProperty<bool> HostsSheetsProperty = AvaloniaProperty.RegisterAttached<WindowSheet, Panel, bool>("HostsSheets");

    private Border? _scrim;

    private Panel? _host;

    private Control? _before;

    private NavigationMethod _how;

    /// <summary>Whether the sheet shows over the window.</summary>
    internal bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>Whether the keyboard moves to the sheet's first control as it opens, and back to where it was as it closes, its focus drawn when it was drawn before.</summary>
    internal bool TakesKeyboard
    {
        get => GetValue(TakesKeyboardProperty);
        set => SetValue(TakesKeyboardProperty, value);
    }

    /// <summary>The sheet: a <c>ctl:SheetBox</c> with the class <c>sheet</c>.</summary>
    [Content]
    internal Control? Sheet
    {
        get => GetValue(SheetProperty);
        set => SetValue(SheetProperty, value);
    }

    public static bool GetHostsSheets(Panel panel) => panel.GetValue(HostsSheetsProperty);

    public static void SetHostsSheets(Panel panel, bool value) => panel.SetValue(HostsSheetsProperty, value);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (_scrim is not { } scrim)
        {
            return;
        }

        if (change.Property == DataContextProperty)
        {
            scrim.DataContext = DataContext;
        }
        else if (change.Property == IsOpenProperty)
        {
            if (TakesKeyboard)
            {
                MoveKeyboard(scrim);
            }

            scrim.IsVisible = IsOpen;
        }
    }

    // After the sheet is laid out: a control not shown yet takes no focus.
    private void MoveKeyboard(Border scrim)
    {
        if (IsOpen)
        {
            _before = TopLevel.GetTopLevel(scrim)?.FocusManager?.GetFocusedElement() as Control;
            _how = _before?.Classes.Contains(":focus-visible") == true ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (IsOpen && !scrim.IsKeyboardFocusWithin)
                {
                    scrim.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled)?.Focus(_how);
                }
                else if (!IsOpen && _before is { IsEffectivelyVisible: true, IsFocused: false } before && TopLevel.GetTopLevel(before) is not null)
                {
                    before.Focus(_how);
                }
            },
            DispatcherPriority.Loaded);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The scrim is made once the view has named this control, so it carries the name before anything styles it.
        _scrim ??= new Border { Name = Name, Classes = { "backdrop" }, Child = Sheet, DataContext = DataContext, IsVisible = IsOpen };

        if (this.GetVisualAncestors().OfType<Panel>().FirstOrDefault(GetHostsSheets) is { } host)
        {
            // A removal still waiting from the last detach goes first, so the scrim has one parent.
            (_scrim.Parent as Panel)?.Children.Remove(_scrim);
            _host = host;

            // Just over the window's content, its first child, and under everything the shell puts over it later: its own asks, the
            // touch wait, Uninstall and its toasts, which stay on top and answer while a place's sheet is open.
            host.Children.Insert(Math.Min(1, host.Children.Count), _scrim);
        }
        else if (!VisualChildren.Contains(_scrim))
        {
            LogicalChildren.Add(_scrim);
            VisualChildren.Add(_scrim);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        // The host may be detaching too, walking its children as it does, so the scrim leaves it once that walk is over, unless a sheet
        // attached again meanwhile has taken it.
        if (_host is { } host && _scrim is { } scrim)
        {
            _host = null;
            Dispatcher.UIThread.Post(() =>
            {
                if (_host is null)
                {
                    host.Children.Remove(scrim);
                }
            });
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_host is null)
        {
            _scrim?.Measure(availableSize);
        }

        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_host is null)
        {
            _scrim?.Arrange(new Rect(finalSize));
        }

        return finalSize;
    }
}
