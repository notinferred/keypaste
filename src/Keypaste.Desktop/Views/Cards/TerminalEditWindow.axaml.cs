using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class TerminalEditWindow : PromptWindow
{
    private readonly ScrollViewer _changes;

    public TerminalEditWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();

        _changes = this.FindControl<ScrollViewer>("ChangesScroll")!;
        var title = this.FindControl<TextBlock>("TitleText")!;
        var whole = this.FindControl<TextBlock>("WholeNameText")!;
        var more = this.FindControl<TextBlock>("MoreText")!;

        title.SizeChanged += (_, _) => whole.IsVisible = IsCut(title);

        // Whatever the offset, since hiding it at the end would move the answers under the pointer.
        _changes.ScrollChanged += (_, _) => more.IsVisible = Overflows;

        // The box is no Tab stop, so Deny stays the first; the card's own rules for keys run before this and handle the ones it ignores.
        AddHandler(KeyDownEvent, OnScrollKey, RoutingStrategies.Tunnel);
    }

    internal TerminalEditWindow(TerminalEditViewModel request)
        : this() => DataContext = request;

    private bool Overflows => _changes.Extent.Height > _changes.Viewport.Height + 0.5;

    private static bool IsCut(TextBlock title) =>
        title.TextLayout.TextLines.Any(line => line.HasCollapsed) || title.TextLayout.TextLines.Sum(line => line.Length) < title.Text?.Length;

    private void OnScrollKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || !Overflows)
        {
            return;
        }

        var line = Token.Of<double>("KpCardChangeLineHeight");
        double? by = e.Key switch
        {
            Key.Up => -line,
            Key.Down => line,
            Key.PageUp => -_changes.Viewport.Height,
            Key.PageDown => _changes.Viewport.Height,
            _ => null,
        };

        if (by is { } distance)
        {
            var end = _changes.Extent.Height - _changes.Viewport.Height;
            _changes.Offset = _changes.Offset.WithY(Math.Clamp(_changes.Offset.Y + distance, 0, end));
            e.Handled = true;
        }
    }
}
