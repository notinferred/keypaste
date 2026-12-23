using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Keypaste.Desktop.Controls;

/// <summary>A floating report, its optional action and a separately named dismissal.</summary>
internal sealed class ToastBox : TemplatedControl
{
    internal static readonly StyledProperty<string?> MessageProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(Message));

    internal static readonly StyledProperty<string?> DetailsProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(Details));

    internal static readonly StyledProperty<string?> MessageWordsProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(MessageWords));

    internal static readonly StyledProperty<string?> MessageTipProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(MessageTip));

    internal static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(Icon));

    internal static readonly StyledProperty<string?> ActionTextProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(ActionText));

    internal static readonly StyledProperty<string?> ActionTipProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(ActionTip));

    internal static readonly StyledProperty<string?> KeyTextProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(KeyText));

    internal static readonly StyledProperty<string?> CountdownProperty =
        AvaloniaProperty.Register<ToastBox, string?>(nameof(Countdown));

    internal static readonly StyledProperty<ICommand?> ActionCommandProperty =
        AvaloniaProperty.Register<ToastBox, ICommand?>(nameof(ActionCommand));

    internal static readonly StyledProperty<ICommand?> DismissCommandProperty =
        AvaloniaProperty.Register<ToastBox, ICommand?>(nameof(DismissCommand));

    internal static readonly StyledProperty<bool> ShowsActionProperty =
        AvaloniaProperty.Register<ToastBox, bool>(nameof(ShowsAction), true);

    private TopLevel? _window;

    internal string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    internal string? Details
    {
        get => GetValue(DetailsProperty);
        set => SetValue(DetailsProperty, value);
    }

    internal string? MessageWords
    {
        get => GetValue(MessageWordsProperty);
        set => SetValue(MessageWordsProperty, value);
    }

    internal string? MessageTip
    {
        get => GetValue(MessageTipProperty);
        set => SetValue(MessageTipProperty, value);
    }

    internal string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    internal string? ActionText
    {
        get => GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    internal string? ActionTip
    {
        get => GetValue(ActionTipProperty);
        set => SetValue(ActionTipProperty, value);
    }

    internal string? KeyText
    {
        get => GetValue(KeyTextProperty);
        set => SetValue(KeyTextProperty, value);
    }

    internal string? Countdown
    {
        get => GetValue(CountdownProperty);
        set => SetValue(CountdownProperty, value);
    }

    internal ICommand? ActionCommand
    {
        get => GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    internal ICommand? DismissCommand
    {
        get => GetValue(DismissCommandProperty);
        set => SetValue(DismissCommandProperty, value);
    }

    internal bool ShowsAction
    {
        get => GetValue(ShowsActionProperty);
        set => SetValue(ShowsActionProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // On detach the visual root can be a host without a route back to the window's live text.
        Announcer.ClearReport(this, _window);
        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MessageProperty || change.Property == DetailsProperty || change.Property == DismissCommandProperty)
        {
            if (!string.IsNullOrEmpty(Announcer.GetSays(this)))
            {
                Announcer.ClearReport(this);
            }

            // Announce the whole report once. A ticking countdown is visual feedback only.
            Announcer.SetSays(this, DismissCommand is null ? null : Details is { Length: > 0 } details ? $"{Message}\n{details}" : Message);
        }

        if (change.Property == DetailsProperty)
        {
            PseudoClasses.Set(":tall", !string.IsNullOrEmpty(Details));
        }

        if (change.Property == IsVisibleProperty && !IsVisible)
        {
            Announcer.ClearReport(this);
        }

        if (change.Property == ActionTextProperty || change.Property == ShowsActionProperty)
        {
            PseudoClasses.Set(":action", ShowsAction && !string.IsNullOrEmpty(ActionText));
        }
    }
}
